using System.Collections.Generic;
using System.Reflection;
using MuckVR.Diagnostics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MuckVR
{
    /// <summary>
    /// Sweeps the visible weapon and resolves new physical contacts.
    /// </summary>
    public static class VRMeleeCombat
    {
        // A single warped target or dropped frame cannot spend an unbounded amount
        // of the headset frame on one collider pair.
        private const int MaxSweepSubdivisions = 128;
        private const float StrikeSpeed = 1f; // Physical metres per second.
        private const float LightStrikeSpeed = StrikeSpeed * .5f;
        private const float StrokePauseSeconds = .06f;
        private const float StockCleaveRadius = 3f;
        private enum SurfaceSearch { None, Ore, Bark }
        private static readonly int EnemyLayer = LayerMask.GetMask("Enemy");
        private static readonly int ResourceLayer = LayerMask.GetMask("Object");
        private static readonly int MeleeCoverLayers = LayerMask.GetMask("Ground", "Object");
        private static readonly FieldInfo AttackTimeField =
            typeof(UseInventory).GetField("attackTime", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly VRMeleeRecovery recovery = new VRMeleeRecovery();
        private struct Contact
        {
            public Collider collider;
            public Hitable hitable;
            public Vector3 point;
            public float timeOfImpact;
            public float distanceFromStrikeCenter;
            public float impactSpeed;
            public Vector3 outward;
            public TargetPullback pullback;
            public bool followedSoftContact;
            public bool isBuild;
            public bool assistedCleave;
        }

        private sealed class HitLock
        {
            public Collider[] colliders;
            public Vector3 outwardInTarget;
            public int stroke;
            public TargetPullback pullback;
            public bool withdrew;
            public bool assistedCleave;
        }

        private struct TargetPullback
        {
            public Collider contactCollider;
            public Vector3 pointInController;
            public Vector3 contactInTrackingSpace;
            public Vector3 outwardInTrackingSpace;
            public float requiredTravel;
            public bool renderedSurface;
            public bool expandedMobStrike;

            public bool HasWithdrawn(VRManager rig, Pose controller, Bounds weapon, Vector3 position, Quaternion rotation)
            {
                if (contactCollider == null)
                    return false;
                bool solid = contactCollider.enabled && contactCollider.gameObject.activeInHierarchy;
                Vector3 outward = solid && !renderedSurface && IsConvexQueryShape(contactCollider)
                    ? (weapon.center - contactCollider.ClosestPoint(weapon.center)).normalized
                    : rig.transform.TransformDirection(outwardInTrackingSpace);
                Vector3 point = controller.position + controller.rotation * pointInController;
                return Vector3.Dot(point - contactInTrackingSpace, rig.transform.InverseTransformDirection(outward)) >= requiredTravel &&
                    (!solid || renderedSurface || !ContainsOverlap(contactCollider, position - outward * (requiredTravel * lastRigScale), rotation,
                        contactCollider.transform.position, contactCollider.transform.rotation, expandedMobStrike ? mobStrikeBox : null));
            }
        }

        private struct ColliderPose
        {
            public Collider collider;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 scale;
            public Bounds bounds;
        }

        private static GameObject proxyObject;
        private static Scene proxyScene;
        private static MeshCollider proxyCollider;
        private static BoxCollider strikeBox;
        private static BoxCollider mobStrikeBox;
        private static MeshCollider exactMeshProxyCollider;
        private static MeshFilter proxySource;
        private static Mesh proxyMesh;
        private static Mesh generatedStrikeMesh;
        private static Vector3[] strikeVertices;
        private static bool isRock;
        private static Bounds activeStrikeBounds;
        private static HitBox cachedHitBox;
        private static Collider[] candidateBuffer = new Collider[32];
        private static readonly List<Contact> contacts = new List<Contact>(16);
        private static readonly HashSet<Hitable> directTargets = new HashSet<Hitable>();
        private static readonly Comparer<Contact> contactOrder = Comparer<Contact>.Create(CompareContacts);
        private static readonly Dictionary<Hitable, HitLock> hitLocks = new Dictionary<Hitable, HitLock>();
        private static readonly List<Hitable> releasedTargets = new List<Hitable>();
        private static readonly List<Collider> candidateColliders = new List<Collider>(32);
        private static readonly HashSet<Collider> candidateSet = new HashSet<Collider>();
        private static readonly HashSet<Collider> visibleSurfaceOnly = new HashSet<Collider>();
        private static ResourceManager oreWorld;
        private static float oreSearchPadding;
        private static Dictionary<Collider, ColliderPose> previousTargetPoses = new Dictionary<Collider, ColliderPose>(32);
        private static Dictionary<Collider, ColliderPose> currentTargetPoses = new Dictionary<Collider, ColliderPose>(32);
        private static HashSet<Collider> previousSoftContacts = new HashSet<Collider>();
        private static HashSet<Collider> currentSoftContacts = new HashSet<Collider>();
        private static bool proxyFailureLogged;
        private static bool recoveryTimingWarningLogged;
        private static UseInventory recoveryInventory;
        private static PlayerMovement recoveryPlayer;
        private static InventoryItem heldItem;
        private static int trackedDevice = -1;
        private static int rigTurnFrame = -1;
        private static float lastRigScale;
        private static int stroke;
        private static Vector3 strokeDirection;
        private static float strokeIdleSeconds;
        private static float cleaveMultiplier;
        private static float strokeCharge;
        private static bool juiceCountedThisStroke;
        private static PowerupCalculations.DamageResult damageRoll;
        private static bool attackHasHit;
        private static bool cleaveArmed;
        private static bool attackStartedOnBuild;
        private static bool previousPoseValid;
        private static Vector3 previousWeaponPosition;
        private static Quaternion previousWeaponRotation;
        private static Vector3 previousWeaponScale;
        private static Bounds previousWeaponBounds;
        private static Vector3 previousControllerPosition;
        private static Quaternion previousControllerRotation;
        private static bool supportedLastFrame;
        private static Quaternion previousSupportSteering = Quaternion.identity;

        private static bool GameplayAllowsMelee(VRManager rig, bool left)
        {
            var player = LocalClient.instance;
            return MuckVRPlugin.VREnabled.Value && rig != null &&
                (left ? rig.LeftControllerTracked : rig.RightControllerTracked) &&
                VRMovementController.CanUseWorld(PlayerInput.Instance, PlayerMovement.Instance) &&
                player != null && GameManager.players != null &&
                GameManager.players.TryGetValue(player.myId, out var localPlayer) && localPlayer != null && !localPlayer.dead &&
                !VRPointerInputModule.PointerOverUI;
        }

        internal static void MeasureOreReach(ResourceGenerator generator)
        {
            if (ResourceManager.Instance == null || generator.resourcePrefabs == null)
                return;
            if (oreWorld != ResourceManager.Instance)
            {
                oreWorld = ResourceManager.Instance;
                oreSearchPadding = 0f;
            }
            float maxScale = Mathf.Max(Mathf.Abs(generator.randomScale.x), Mathf.Abs(generator.randomScale.y));
            foreach (var spawn in generator.resourcePrefabs)
            {
                GameObject prefab = spawn?.prefab;
                if (prefab == null || !prefab.TryGetComponent<HitableRock>(out _) ||
                    !prefab.TryGetComponent(out SphereCollider sphere) || !prefab.TryGetComponent(out MeshFilter filter))
                    continue;
                Mesh mesh = filter.sharedMesh;
                if (mesh == null || !mesh.isReadable)
                    continue;

                // The farthest visible vertex bounds the protrusion at every
                // ore rotation and at the generator's largest spawn scale.
                float radiusSquared = 0f;
                foreach (Vector3 vertex in mesh.vertices)
                    radiusSquared = Mathf.Max(radiusSquared, (vertex - sphere.center).sqrMagnitude);
                float padding = (Mathf.Sqrt(radiusSquared) - sphere.radius) * maxScale;
                oreSearchPadding = Mathf.Max(oreSearchPadding, padding);
            }
        }

        private static bool IsMeleeItem(InventoryItem item)
        {
            return item != null && item.type != InventoryItem.ItemType.Bow && item.tag != InventoryItem.ItemTag.Food;
        }

        private static bool OwnsLocalInventory(UseInventory inventory)
        {
            return MuckVRPlugin.VREnabled.Value && VRManager.Instance != null &&
                inventory != null && UseInventory.Instance == inventory;
        }

        internal static bool OwnsLocalMeleeUse(UseInventory inventory)
        {
            return OwnsLocalInventory(inventory) && IsMeleeItem(Hotbar.Instance?.currentItem);
        }

        internal static bool OwnsLocalHitbox(HitBox hitBox) =>
            OwnsLocalInventory(UseInventory.Instance) && UseInventory.Instance.hitBox == hitBox;

        internal static void CancelForRigTurn()
        {
            rigTurnFrame = Time.frameCount;
            ResetContactHistory();
            VRBodyController.Instance?.ResetHeldWeight();
        }

        internal static void RebaseForSmoothTurn(Vector3 pivot, Quaternion rotation)
        {
            if (!previousPoseValid)
                return;

            // Compare the weapon at both ends of the sweep in the new virtual heading.
            // Targets and physical controller motion keep their original reference spaces.
            Vector3 translation = pivot - rotation * pivot;
            previousWeaponPosition = translation + rotation * previousWeaponPosition;
            previousWeaponRotation = rotation * previousWeaponRotation;
            previousWeaponBounds = WorldBounds(Matrix4x4.TRS(translation, rotation, Vector3.one), previousWeaponBounds);
        }

        internal static void ResetContactHistory()
        {
            hitLocks.Clear();
            previousTargetPoses.Clear();
            currentTargetPoses.Clear();
            previousSoftContacts.Clear();
            currentSoftContacts.Clear();
            directTargets.Clear();
            previousPoseValid = false;
            supportedLastFrame = false;
            previousSupportSteering = Quaternion.identity;
            heldItem = null;
            EndStroke();
        }

        private static void EndStroke()
        {
            stroke++;
            strokeDirection = Vector3.zero;
            strokeIdleSeconds = 0f;
            attackHasHit = false;
            attackStartedOnBuild = false;
            cleaveMultiplier = 1f;
            cleaveArmed = false;
            strokeCharge = 1f;
            juiceCountedThisStroke = false;
        }

        internal static void CaptureContactFrame()
        {
            bool fromGrab = VRPhysicalPickup.TryGetHeldTool(out InventoryItem item, out MeshFilter source, out bool left);
            if (!fromGrab && !VRBowController.HasGrabbedBow)
            {
                item = Hotbar.Instance?.currentItem;
                left = VRHotbarGrip.HeldInLeftHand;
            }
            UseInventory inventory = UseInventory.Instance;
            PlayerMovement player = PlayerMovement.Instance;
            if (inventory != recoveryInventory || player != recoveryPlayer)
                VRMeleeFeedback.Reset();
            if (inventory != recoveryInventory || player != recoveryPlayer || (player != null && player.dead))
            {
                recovery.Reset();
                recoveryInventory = inventory;
                recoveryPlayer = player;
            }
            if (recovery.IsRecovering && PowerupInventory.Instance != null && PlayerStatus.Instance != null)
                recovery.Advance(Time.time, PowerupInventory.Instance.GetAttackSpeedMultiplier(null));

            HitBox hitBox = inventory?.hitBox;
            VRManager rig = VRManager.Instance;
            if (!IsMeleeItem(item) || hitBox == null || Time.frameCount == rigTurnFrame || !GameplayAllowsMelee(rig, left))
            {
                ResetContactHistory();
                return;
            }

            int device = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            Transform hand = left ? rig.LeftController : rig.RightController;
            float scale = rig.transform.lossyScale.x;
            if (item != heldItem || hitBox != cachedHitBox || device != trackedDevice ||
                !Mathf.Approximately(scale, lastRigScale))
            {
                ResetContactHistory();
                heldItem = item;
                cachedHitBox = hitBox;
                trackedDevice = device;
                lastRigScale = scale;
                proxyFailureLogged = false;
            }
            if (!fromGrab)
                source = VRWeaponController.GetVisibleWeaponMeshFilter(item);
            if (!TryPrepareProxy(item, source))
            {
                previousPoseValid = false;
                LogProxyFailureOnce(item);
                return;
            }

            Quaternion handRotation = hand.localRotation;
            Quaternion steering = Quaternion.identity;
            bool supported = VRBodyController.Instance?.TryGetSupportSteering(source, out steering) == true;
            Quaternion rigRotation = rig.transform.rotation;
            Quaternion localSteering = supported ? Quaternion.Inverse(rigRotation) * steering * rigRotation : Quaternion.identity;
            Quaternion drivenRotation = localSteering * handRotation;
            if (supported != supportedLastFrame)
            {
                // The grip change can shift the displayed weapon without a swing.
                // Retain contact locks and take a fresh sweep sample.
                previousPoseValid = false;
                previousSoftContacts.Clear();
                Quaternion rebase = Quaternion.Inverse(drivenRotation) * previousSupportSteering * handRotation;
                foreach (HitLock locked in hitLocks.Values)
                    locked.pullback.pointInController = rebase * locked.pullback.pointInController;
                supportedLastFrame = supported;
            }
            previousSupportSteering = localSteering;
            var controller = new Pose(hand.localPosition, drivenRotation);

            VRInputManager input = VRInputManager.Instance;
            bool assist = MuckVRPlugin.MeleeTriggerAssist.Value && input != null &&
                (left ? input.LeftTriggerPressed : input.RightTriggerPressed);
            using (VRContactWork.Measure(VRContactWork.Stage.Melee))
            {
                CaptureContacts(hitBox, rig, controller, assist, left);
                ResolveContacts(item, left);
            }
            previousControllerPosition = controller.position;
            previousControllerRotation = controller.rotation;
        }

        private static bool TryPrepareProxy(InventoryItem item, MeshFilter source)
        {
            if (source == null || source.sharedMesh == null)
                return false;

            if (proxyObject == null || proxyCollider == null || exactMeshProxyCollider == null || proxySource != source)
            {
                DestroyProxy();
                if (!proxyScene.IsValid() || !proxyScene.isLoaded)
                    proxyScene = SceneManager.CreateScene("MuckVR Melee Queries",
                        new CreateSceneParameters(LocalPhysicsMode.Physics3D));
                proxyObject = new GameObject("MuckVR melee contact proxy");
                SceneManager.MoveGameObjectToScene(proxyObject, proxyScene);
                proxyCollider = proxyObject.AddComponent<MeshCollider>();
                proxyCollider.convex = true;
                strikeBox = proxyObject.AddComponent<BoxCollider>();
                strikeBox.enabled = false;
                mobStrikeBox = proxyObject.AddComponent<BoxCollider>();
                exactMeshProxyCollider = proxyObject.AddComponent<MeshCollider>();
                proxySource = source;
            }

            Mesh mesh = source.sharedMesh;
            try
            {
                if (proxyMesh != mesh)
                {
                    previousPoseValid = false;
                    exactMeshProxyCollider.sharedMesh = null;
                    proxyCollider.sharedMesh = null;
                    if (generatedStrikeMesh != null)
                        Object.Destroy(generatedStrikeMesh);
                    generatedStrikeMesh = null;

                    isRock = item.type == InventoryItem.ItemType.Axe && VRStockMesh.IsRock(mesh);
                    bool hasProfile = VRMeleeStrikeGeometry.TryGetStrikeBounds(item, mesh, out activeStrikeBounds);
                    if (hasProfile)
                        generatedStrikeMesh = VRMeleeStrikeGeometry.CreateStrikeMesh(mesh, activeStrikeBounds, Application.dataPath);
                    else
                        activeStrikeBounds = mesh.bounds;

                    // PhysX must receive CPU-readable geometry for both query
                    // colliders. Use the measured bounds if the stock profile
                    // exists but its installed bytes could not be read.
                    Mesh readableMesh = hasProfile ? generatedStrikeMesh : (mesh.isReadable ? mesh : null);
                    if (readableMesh != null)
                        activeStrikeBounds = readableMesh.bounds;
                    strikeVertices = readableMesh != null ? readableMesh.vertices : null;
                    strikeBox.center = activeStrikeBounds.center;
                    strikeBox.size = activeStrikeBounds.size;
                    strikeBox.enabled = isRock || (hasProfile && readableMesh == null);
                    proxyCollider.enabled = readableMesh != null;
                    // Use the Rock's closed outer shape at the equipped scale. Its
                    // recessed faces can otherwise miss shallow contacts at the silhouette.
                    exactMeshProxyCollider.enabled = readableMesh != null && !isRock;
                    proxyCollider.sharedMesh = readableMesh;
                    exactMeshProxyCollider.sharedMesh = exactMeshProxyCollider.enabled ? readableMesh : null;
                    proxyMesh = mesh;
                }
            }
            catch (System.Exception ex)
            {
                MuckVRPlugin.PluginLogger?.LogError(
                    $"Could not cook VR melee contact mesh for '{item.name}': {ex.GetType().Name}: {ex.Message}");
                DestroyProxy();
                return false;
            }

            return strikeBox.enabled || (proxyCollider.sharedMesh != null && proxyCollider.enabled);
        }

        private static void ReadWeaponPose(out Vector3 position, out Quaternion rotation,
            out Vector3 scale, out Bounds bounds)
        {
            Transform visibleWeapon = proxySource.transform;
            position = visibleWeapon.position;
            rotation = visibleWeapon.rotation;
            scale = visibleWeapon.lossyScale;
            proxyObject.transform.localScale = scale;

            bounds = WorldBounds(visibleWeapon.localToWorldMatrix, activeStrikeBounds);
        }

        private static Bounds WorldBounds(Matrix4x4 matrix, Bounds meshBounds)
        {
            Vector3 x = matrix.MultiplyVector(Vector3.right * meshBounds.extents.x);
            Vector3 y = matrix.MultiplyVector(Vector3.up * meshBounds.extents.y);
            Vector3 z = matrix.MultiplyVector(Vector3.forward * meshBounds.extents.z);
            Vector3 extents = new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            return new Bounds(matrix.MultiplyPoint3x4(meshBounds.center), extents * 2f);
        }

        private static void DestroyProxy()
        {
            if (proxyObject != null)
                Object.Destroy(proxyObject);
            if (generatedStrikeMesh != null)
                Object.Destroy(generatedStrikeMesh);
            proxyObject = null;
            proxyCollider = null;
            strikeBox = null;
            mobStrikeBox = null;
            exactMeshProxyCollider = null;
            proxySource = null;
            proxyMesh = null;
            generatedStrikeMesh = null;
            strikeVertices = null;
            isRock = false;
            previousPoseValid = false;
        }

        private static void CaptureContacts(HitBox hitBox, VRManager rig, Pose controller, bool assist, bool left)
        {
            contacts.Clear();
            candidateColliders.Clear();
            candidateSet.Clear();
            visibleSurfaceOnly.Clear();
            currentTargetPoses.Clear();
            currentSoftContacts.Clear();
            ReadWeaponPose(out Vector3 currentPosition, out Quaternion currentRotation,
                out Vector3 currentScale, out Bounds currentBounds);
            Physics.SyncTransforms();
            if (previousPoseValid && currentScale != previousWeaponScale)
                previousPoseValid = false;
            int enemyMask = hitBox.whatIsHittable.value & EnemyLayer;
            float mobPadding = enemyMask == 0 ? 0f : PrepareMobStrikeBox(currentScale, left);
            float mobPaddingDiagonal = mobPadding * Mathf.Sqrt(3f);
            Bounds queryBounds = currentBounds;
            float radius = Vector3.Distance(currentPosition, currentBounds.center) + currentBounds.extents.magnitude;
            float elapsed = Time.unscaledDeltaTime;
            float controllerTravel = Vector3.Distance(previousControllerPosition, controller.position) +
                Quaternion.Angle(previousControllerRotation, controller.rotation) * Mathf.Deg2Rad *
                (Vector3.Distance(currentPosition, rig.transform.TransformPoint(controller.position)) + radius) / lastRigScale;
            bool canStrike = previousPoseValid && elapsed > 0f && controllerTravel > 0f &&
                (assist || controllerTravel >= LightStrikeSpeed * elapsed);
            Vector3 strikeCenter = rig.transform.InverseTransformPoint(currentBounds.center);
            Vector3 centerInController = Quaternion.Inverse(controller.rotation) * (strikeCenter - controller.position);
            UpdateStroke(ControllerMotionAt(controller, centerInController), canStrike, elapsed);
            ReleaseClearedTargets(currentBounds, currentPosition, currentRotation, hitBox.whatIsHittable, rig, controller);
            float rotationAngle = 0f;
            if (previousPoseValid)
            {
                queryBounds.Encapsulate(previousWeaponBounds);
                rotationAngle = Quaternion.Angle(previousWeaponRotation, currentRotation);
                float previousRadius = Vector3.Distance(previousWeaponPosition, previousWeaponBounds.center) + previousWeaponBounds.extents.magnitude;
                float maxRadius = Mathf.Max(radius, previousRadius);
                float rotationArc = maxRadius * rotationAngle * Mathf.Deg2Rad;
                queryBounds.Expand(Vector3.one * rotationArc);
            }

            Bounds mobQueryBounds = queryBounds;
            if (mobPadding > 0f)
            {
                // The larger box rotates with the blade or head. Use its
                // diagonal for a conservative broad phase at every angle.
                mobQueryBounds.Expand(2f * mobPaddingDiagonal);
                AddCandidates(queryBounds, hitBox.whatIsHittable.value & ~enemyMask);
                AddCandidates(mobQueryBounds, enemyMask);
            }
            else
                AddCandidates(queryBounds, hitBox.whatIsHittable);
            float barkSearchPadding = 0f;
            if (isRock && proxyCollider.sharedMesh != null && previousPoseValid &&
                (previousSoftContacts.Count > 0 || previousWeaponPosition != currentPosition || previousWeaponRotation != currentRotation))
            {
                // Tree bark can flare outside the stock trunk box. Search one
                // fitted Rock radius beyond that box for real surface contact.
                barkSearchPadding = Vector3.Scale(activeStrikeBounds.extents, currentScale).magnitude;
                Bounds barkBounds = queryBounds;
                barkBounds.Expand(barkSearchPadding * 2f);
                AddCandidates(barkBounds, hitBox.whatIsHittable.value & ResourceLayer, SurfaceSearch.Bark);
            }
            else if (heldItem.type == InventoryItem.ItemType.Pickaxe && oreWorld == ResourceManager.Instance && oreSearchPadding > 0f)
            {
                Bounds oreBounds = queryBounds;
                oreBounds.Expand(oreSearchPadding * 2f);
                AddCandidates(oreBounds, hitBox.whatIsHittable.value & ResourceLayer, SurfaceSearch.Ore);
            }

            // Compare moving targets at both ends of the strike sweep.
            foreach (ColliderPose previousTarget in previousTargetPoses.Values)
            {
                Collider candidate = previousTarget.collider;
                if (candidate == null || !candidate.enabled || !candidate.gameObject.activeInHierarchy ||
                    candidate.isTrigger || (hitBox.whatIsHittable.value & (1 << candidate.gameObject.layer)) == 0 ||
                    candidateSet.Contains(candidate))
                    continue;

                Bounds targetSweepBounds = previousTarget.bounds;
                Bounds targetCurrentBounds = candidate.bounds;
                targetSweepBounds.Encapsulate(targetCurrentBounds);
                float targetRadius = Mathf.Max(
                    Vector3.Distance(previousTarget.position, previousTarget.bounds.center) + previousTarget.bounds.extents.magnitude,
                    Vector3.Distance(candidate.transform.position, targetCurrentBounds.center) + targetCurrentBounds.extents.magnitude);
                float targetRotation = Quaternion.Angle(previousTarget.rotation, candidate.transform.rotation);
                float targetArc = targetRadius * targetRotation * Mathf.Deg2Rad;
                targetSweepBounds.Expand(Vector3.one * targetArc);
                Bounds candidateBounds = (enemyMask & (1 << candidate.gameObject.layer)) != 0 ? mobQueryBounds : queryBounds;
                if (targetSweepBounds.Intersects(candidateBounds))
                {
                    candidateColliders.Add(candidate);
                    candidateSet.Add(candidate);
                }
            }

            for (int i = 0; i < candidateColliders.Count; i++)
            {
                Collider candidate = candidateColliders[i];
                if (candidate == null || candidate == proxyCollider || candidate == exactMeshProxyCollider)
                    continue;

                ColliderPose currentTarget = ReadPose(candidate);
                currentTargetPoses[candidate] = currentTarget;
                if (!previousPoseValid)
                    continue;
                bool hasPreviousTarget = previousTargetPoses.TryGetValue(candidate, out ColliderPose previousTarget) &&
                    previousTarget.scale == currentTarget.scale;
                ColliderPose? startTarget = hasPreviousTarget ? (ColliderPose?)previousTarget : null;

                Hitable hitable = candidate.transform.root.GetComponent<Hitable>();
                if (hitable == null || (hitLocks.TryGetValue(hitable, out HitLock locked) &&
                    (!locked.withdrew || locked.pullback.contactCollider != candidate)))
                    continue;
                if (hitable is HitableActor actor && (actor.GetId() == LocalClient.instance.myId ||
                    GameManager.gameSettings.friendlyFire == GameSettings.FriendlyFire.Off))
                    continue;

                float hitFraction = 1f;
                Vector3 separationDirection = Vector3.zero;
                float separationDistance = 0f;
                bool followedSoftContact = false;
                Vector3 surfacePoint = default;
                bool sceneryHit = false;
                bool sceneryReady = false;
                bool foundContact = false;
                bool expandedMobStrike = false;
                bool surfaceOnly = visibleSurfaceOnly.Contains(candidate);
                if (hitable is HitableResource &&
                    VRScenerySurface.TryGet(candidate, queryBounds, out VRScenerySurface surface))
                {
                    // Test the actual striking surface against the resource
                    // mesh. Use the same contact boundary for slow approaches.
                    Mesh strike = proxyCollider.sharedMesh;
                    VRHeldMeshShape strikeSurface = strike != null ? VRHeldMeshShape.For(strike, Application.dataPath) : null;
                    if (strikeSurface != null)
                    {
                        bool pending = previousSoftContacts.Contains(candidate);
                        bool touching = pending;
                        if (!canStrike && currentPosition == previousWeaponPosition && currentRotation == previousWeaponRotation)
                            sceneryReady = true;
                        else
                            sceneryHit = TryFindSceneryStrike(strikeSurface, surface, new Pose(currentPosition, currentRotation),
                                currentScale, pending, out separationDirection, out surfacePoint, out hitFraction,
                                out sceneryReady, out touching);
                        if (surfaceOnly && barkSearchPadding > 0f && sceneryHit &&
                            (candidate.ClosestPoint(surfacePoint) - surfacePoint).sqrMagnitude > barkSearchPadding * barkSearchPadding)
                            continue;
                        if ((!canStrike && sceneryHit) || (pending && !sceneryHit && touching))
                            RememberSoftContact(candidate, hitable);
                        foundContact = canStrike && sceneryHit;
                    }
                }
                // Targets found beyond their stock collider need a mesh contact.
                if (surfaceOnly && !sceneryHit)
                    continue;
                if (!sceneryReady)
                {
                    foundContact = canStrike && FindContactFraction(candidate, startTarget,
                        currentPosition, currentRotation, radius, out hitFraction,
                        out separationDirection, out separationDistance);
                }
                if (!foundContact && !sceneryReady)
                {
                    // A soft first touch is allowed to turn into an impact as the weapon moves
                    // farther in. Existing overlap after equipping or tracking loss cannot.
                    bool pendingTouch = previousSoftContacts.Contains(candidate);
                    if ((!canStrike || pendingTouch) && ComputePenetrationAt(candidate, currentPosition, currentRotation,
                        currentTarget.position, currentTarget.rotation, out separationDirection, out separationDistance))
                    {
                        bool wasInside = ComputePenetrationAt(candidate, previousWeaponPosition, previousWeaponRotation,
                            hasPreviousTarget ? previousTarget.position : currentTarget.position,
                            hasPreviousTarget ? previousTarget.rotation : currentTarget.rotation, out _, out float previousDepth);
                        if (!wasInside || pendingTouch)
                            RememberSoftContact(candidate, hitable);
                        followedSoftContact = canStrike && pendingTouch && wasInside && separationDistance > previousDepth;
                        foundContact = followedSoftContact;
                        hitFraction = 1f;
                    }
                }
                if (!foundContact && canStrike && mobPadding > 0f &&
                    (enemyMask & (1 << candidate.gameObject.layer)) != 0 && IsHostileMob(hitable))
                {
                    expandedMobStrike = FindContactFraction(candidate, startTarget, currentPosition, currentRotation,
                        radius + mobPaddingDiagonal, out hitFraction, out separationDirection, out separationDistance, mobStrikeBox);
                    foundContact = expandedMobStrike;
                }
                if (!foundContact)
                    continue;

                Vector3 localCenterOffset = Quaternion.Inverse(currentRotation) * (currentBounds.center - currentPosition);
                Vector3 contactPosition = previousPoseValid
                    ? Vector3.Lerp(previousWeaponPosition, currentPosition, hitFraction)
                    : currentPosition;
                Quaternion contactRotation = previousPoseValid
                    ? Quaternion.Slerp(previousWeaponRotation, currentRotation, hitFraction)
                    : currentRotation;
                Vector3 contactCenter = contactPosition + contactRotation * localCenterOffset;
                Vector3 targetSamplePosition = hasPreviousTarget
                    ? Vector3.Lerp(previousTarget.position, currentTarget.position, hitFraction)
                    : currentTarget.position;
                Quaternion targetSampleRotation = hasPreviousTarget
                    ? Quaternion.Slerp(previousTarget.rotation, currentTarget.rotation, hitFraction)
                    : currentTarget.rotation;
                Vector3 targetSampleScale = hasPreviousTarget
                    ? Vector3.Lerp(previousTarget.scale, currentTarget.scale, hitFraction)
                    : currentTarget.scale;
                Vector3 targetLocalPoint = InversePosePoint(
                    contactCenter + separationDirection * separationDistance,
                    targetSamplePosition, targetSampleRotation, targetSampleScale);
                Vector3 centerInCurrentTargetPose = TransformPosePoint(
                    targetLocalPoint, currentTarget.position, currentTarget.rotation, currentTarget.scale);
                Vector3 targetOutward = currentTarget.rotation *
                    (Quaternion.Inverse(targetSampleRotation) * separationDirection);
                Vector3 currentTargetPoint = EstimateSurfacePoint(candidate, centerInCurrentTargetPose, targetOutward);
                Vector3 closestTargetLocalPoint = InversePosePoint(currentTargetPoint,
                    currentTarget.position, currentTarget.rotation, currentTarget.scale);
                Vector3 point = TransformPosePoint(closestTargetLocalPoint,
                    targetSamplePosition, targetSampleRotation, targetSampleScale);
                if (sceneryHit)
                    point = surfacePoint;
                // Recover this point on the same visible weapon at both ends of
                // the sweep. Separately move it by the controller delta in the
                // tracking space, so locomotion and avatar motion cannot swing it.
                Vector3 weaponPoint = Quaternion.Inverse(contactRotation) * (point - contactPosition);
                if (expandedMobStrike)
                {
                    // The larger hitbox changes reach only. Measure swing speed on
                    // the real strike envelope so the added reach cannot boost Enforcer.
                    Vector3 localPoint = InversePosePoint(point, contactPosition, contactRotation, currentScale);
                    weaponPoint = Vector3.Scale(activeStrikeBounds.ClosestPoint(localPoint), currentScale);
                    if (IsBehindMeleeCover(rig, controller, hitFraction, contactPosition + contactRotation * weaponPoint, point))
                        continue;
                }
                Vector3 currentPoint = currentPosition + currentRotation * weaponPoint;
                Vector3 previousPoint = previousWeaponPosition + previousWeaponRotation * weaponPoint;
                Vector3 trackingPoint = rig.transform.InverseTransformPoint(currentPoint);
                Vector3 controllerPoint = Quaternion.Inverse(controller.rotation) * (trackingPoint - controller.position);
                Vector3 trackingDelta = ControllerMotionAt(controller, controllerPoint);
                Vector3 physicalDelta = rig.transform.TransformVector(trackingDelta);
                if (!IsImpactMotion(currentPoint - previousPoint, physicalDelta, separationDirection,
                    elapsed, lastRigScale, candidate.contactOffset, assist))
                {
                    if (sceneryHit || ComputePenetrationAt(candidate, currentPosition, currentRotation,
                        currentTarget.position, currentTarget.rotation, out _, out _))
                        RememberSoftContact(candidate, hitable);
                    continue;
                }
                currentSoftContacts.Remove(candidate);
                contacts.Add(new Contact
                {
                    collider = candidate,
                    hitable = hitable,
                    point = point,
                    timeOfImpact = hitFraction,
                    distanceFromStrikeCenter = (point - contactCenter).sqrMagnitude,
                    impactSpeed = physicalDelta.magnitude / elapsed,
                    outward = separationDirection,
                    pullback = MeasurePullback(candidate, rig, controller, centerInController,
                        contactRotation, currentScale, separationDirection, hitFraction, sceneryHit, expandedMobStrike),
                    followedSoftContact = followedSoftContact,
                    isBuild = candidate.transform.CompareTag("Build")
                });
            }

            if (canStrike)
                CaptureCleave(enemyMask, rig, controller, currentBounds, currentScale, currentRotation, elapsed);
            contacts.Sort(contactOrder);
            previousWeaponPosition = currentPosition;
            previousWeaponRotation = currentRotation;
            previousWeaponScale = currentScale;
            previousWeaponBounds = currentBounds;
            previousPoseValid = true;
            var oldPoses = previousTargetPoses;
            previousTargetPoses = currentTargetPoses;
            currentTargetPoses = oldPoses;
            var oldTouches = previousSoftContacts;
            previousSoftContacts = currentSoftContacts;
            currentSoftContacts = oldTouches;
        }

        private static Vector3 ControllerMotionAt(Pose controller, Vector3 point) =>
            (controller.position + controller.rotation * point) -
            (previousControllerPosition + previousControllerRotation * point);

        private static void RememberSoftContact(Collider collider, Hitable target)
        {
            if (currentSoftContacts.Add(collider) && !previousSoftContacts.Contains(collider))
                VRDiag.Verbose(DiagCat.Weapon,
                    $"{heldItem.name} touched {target.name} (target {target.GetId()}) before meeting the impact motion check.");
        }

        private static float PrepareMobStrikeBox(Vector3 scale, bool left)
        {
            Vector3 absoluteScale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            if (Mathf.Min(absoluteScale.x, Mathf.Min(absoluteScale.y, absoluteScale.z)) <= Mathf.Epsilon)
                return 0f;

            Vector3 strikeSize = Vector3.Scale(activeStrikeBounds.size, absoluteScale);
            float padding = VRBodyController.Instance?.TryGetPickupPalm(left, out VRPickupPalm palm) == true
                ? palm.HandSpan
                : .5f * Mathf.Min(strikeSize.x, Mathf.Min(strikeSize.y, strikeSize.z));
            // Ground the extra contact width in the visible hand or the striking
            // part of the tool, with the native sweep radius as the outer limit.
            padding = Mathf.Min(StockCleaveRadius, padding);
            Vector3 size = activeStrikeBounds.size + 2f * padding *
                new Vector3(1f / absoluteScale.x, 1f / absoluteScale.y, 1f / absoluteScale.z);
            if (mobStrikeBox.center != activeStrikeBounds.center)
                mobStrikeBox.center = activeStrikeBounds.center;
            if (mobStrikeBox.size != size)
                mobStrikeBox.size = size;
            return padding;
        }

        private static void AddCandidates(Bounds bounds, int mask, SurfaceSearch surfaceSearch = SurfaceSearch.None)
        {
            if (mask == 0)
                return;
            int count;
            do
            {
                count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents, candidateBuffer,
                    Quaternion.identity, mask, QueryTriggerInteraction.Ignore);
                if (count < candidateBuffer.Length)
                    break;
                System.Array.Resize(ref candidateBuffer, candidateBuffer.Length * 2);
            } while (true);
            for (int i = 0; i < count; i++)
            {
                Collider candidate = candidateBuffer[i];
                if (candidate == null ||
                    (surfaceSearch == SurfaceSearch.Ore &&
                        (!(candidate is SphereCollider) || !candidate.TryGetComponent<HitableRock>(out _))) ||
                    (surfaceSearch == SurfaceSearch.Bark &&
                        (!(candidate is BoxCollider) || !candidate.TryGetComponent<HitableResource>(out _))) ||
                    !candidateSet.Add(candidate))
                    continue;
                candidateColliders.Add(candidate);
                if (surfaceSearch != SurfaceSearch.None)
                    visibleSurfaceOnly.Add(candidate);
            }
        }

        private static bool IsHostileMob(Hitable target)
        {
            Mob mob = (target as HitableMob)?.mob;
            return mob != null && mob.mobType != null &&
                (mob.mobType.behaviour == MobType.MobBehaviour.Enemy ||
                 mob.mobType.behaviour == MobType.MobBehaviour.EnemyMeleeAndRanged ||
                 mob.mobType.behaviour == MobType.MobBehaviour.Dragon);
        }

        private static bool IsBehindMeleeCover(VRManager rig, Pose controller, float fraction, Vector3 weapon, Vector3 target)
        {
            Vector3 grip = rig.transform.TransformPoint(Vector3.Lerp(previousControllerPosition, controller.position, fraction));
            return Physics.Linecast(grip, weapon, MeleeCoverLayers, QueryTriggerInteraction.Ignore) ||
                Physics.Linecast(weapon, target, MeleeCoverLayers, QueryTriggerInteraction.Ignore);
        }

        private static void CaptureCleave(int enemyMask, VRManager rig, Pose controller,
            Bounds weapon, Vector3 scale, Quaternion rotation, float elapsed)
        {
            if (enemyMask == 0)
                return;
            directTargets.Clear();
            float sweepStart = cleaveArmed ? 0f : float.PositiveInfinity;
            foreach (Contact direct in contacts)
            {
                directTargets.Add(direct.hitable);
                if (IsHostileMob(direct.hitable))
                    sweepStart = Mathf.Min(sweepStart, direct.timeOfImpact);
            }
            if (float.IsPositiveInfinity(sweepStart))
                return;

            Vector3 current = weapon.center;
            // Extra reach only applies to the follow-through after the first hit.
            Vector3 previous = Vector3.Lerp(previousWeaponBounds.center, current, sweepStart);
            Vector3 path = current - previous;
            if (path.sqrMagnitude <= Mathf.Epsilon)
                return;
            Vector3 centerInController = Quaternion.Inverse(controller.rotation) *
                (rig.transform.InverseTransformPoint(current) - controller.position);
            Vector3 physical = rig.transform.TransformVector(ControllerMotionAt(controller, centerInController));
            float requiredTravel = StrikeSpeed * elapsed * lastRigScale;
            if (physical.sqrMagnitude < requiredTravel * requiredTravel ||
                Vector3.Dot(physical, path) <= 0f)
                return;

            // After a hostile hit, use the held tool's own reach as follow-through width,
            // capped by the stock camera sweep. The sweep follows the tool's path.
            float reach = Mathf.Min(StockCleaveRadius, Vector3.Distance(current, rig.transform.TransformPoint(controller.position)) + weapon.extents.magnitude);
            int count;
            do
            {
                count = Physics.OverlapCapsuleNonAlloc(previous, current, reach, candidateBuffer,
                    enemyMask, QueryTriggerInteraction.Ignore);
                if (count < candidateBuffer.Length)
                    break;
                System.Array.Resize(ref candidateBuffer, candidateBuffer.Length * 2);
            } while (true);

            for (int i = 0; i < count; i++)
            {
                Collider collider = candidateBuffer[i];
                if (!IsConvexQueryShape(collider))
                    continue;
                Hitable target = collider.transform.root.GetComponent<Hitable>();
                if (!IsHostileMob(target) ||
                    directTargets.Contains(target) || hitLocks.ContainsKey(target))
                    continue;
                Vector3 point = collider.ClosestPoint(previous);
                if (Vector3.Dot(point - previous, physical) <= 0f)
                    continue;
                float segmentFraction = Mathf.Clamp01(Vector3.Dot(point - previous, path) / path.sqrMagnitude);
                float fraction = Mathf.Lerp(sweepStart, 1f, segmentFraction);
                Vector3 sample = previous + path * segmentFraction;
                point = collider.ClosestPoint(sample);
                Vector3 offset = point - sample;
                if (offset.sqrMagnitude > reach * reach || point == sample ||
                    IsBehindMeleeCover(rig, controller, fraction, sample, point))
                    continue;
                Vector3 outward = -offset.normalized;
                contacts.Add(new Contact
                {
                    collider = collider,
                    hitable = target,
                    point = point,
                    timeOfImpact = fraction,
                    distanceFromStrikeCenter = offset.sqrMagnitude,
                    impactSpeed = physical.magnitude / elapsed,
                    outward = outward,
                    pullback = MeasurePullback(collider, rig, controller, centerInController, rotation, scale, outward, fraction),
                    assistedCleave = true
                });
            }
        }

        private static TargetPullback MeasurePullback(Collider collider, VRManager rig, Pose controller,
            Vector3 controllerPoint, Quaternion rotationAtContact, Vector3 scale, Vector3 outward, float fraction,
            bool renderedSurface = false, bool expandedMobStrike = false)
        {
            Vector3 axis = Quaternion.Inverse(rotationAtContact) * outward;
            Vector3 projection = Vector3.Scale(axis, scale);
            Vector3 size = Vector3.Scale(activeStrikeBounds.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            float halfWidth = Vector3.Dot(size, new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z))) * .5f;
            if (strikeVertices != null && (renderedSurface || !UseRockResourceBounds(collider)))
            {
                float minimum = float.PositiveInfinity;
                float maximum = float.NegativeInfinity;
                // Convex cooking preserves the supporting vertices in this direction.
                foreach (Vector3 vertex in strikeVertices)
                {
                    float distance = Vector3.Dot(vertex, projection);
                    minimum = Mathf.Min(minimum, distance);
                    maximum = Mathf.Max(maximum, distance);
                }
                halfWidth = (maximum - minimum) * .5f;
            }
            if (!isRock)
            {
                // Bound the pullback along a blade or spear by its cross section.
                // Long thrusting weapons would otherwise have to retreat by half their length.
                float crossSection = size.x + size.y + size.z - Mathf.Min(size.x, Mathf.Min(size.y, size.z)) -
                    Mathf.Max(size.x, Mathf.Max(size.y, size.z));
                halfWidth = Mathf.Min(halfWidth, crossSection * .5f);
            }
            Quaternion controllerRotation = Quaternion.Slerp(previousControllerRotation, controller.rotation, fraction);
            return new TargetPullback
            {
                contactCollider = collider,
                pointInController = controllerPoint,
                contactInTrackingSpace = Vector3.Lerp(previousControllerPosition, controller.position, fraction) +
                    controllerRotation * controllerPoint,
                outwardInTrackingSpace = rig.transform.InverseTransformDirection(outward),
                requiredTravel = (halfWidth + collider.contactOffset) / lastRigScale,
                renderedSurface = renderedSurface,
                expandedMobStrike = expandedMobStrike
            };
        }

        private static void UpdateStroke(Vector3 motion, bool canStrike, float elapsed)
        {
            if (!previousPoseValid)
            {
                EndStroke();
                return;
            }
            if (!canStrike)
            {
                strokeIdleSeconds += elapsed;
                if (strokeIdleSeconds >= StrokePauseSeconds && (attackHasHit || strokeDirection != Vector3.zero))
                    EndStroke();
                return;
            }

            strokeIdleSeconds = 0f;
            // Compare consecutive directions so a curved sweep can keep one stroke.
            // An intentional reversal can start a new strike immediately.
            if (Vector3.Dot(strokeDirection, motion) < 0f)
                EndStroke();
            if (motion != Vector3.zero)
                strokeDirection = motion.normalized;
        }

        internal static bool IsImpactMotion(Vector3 visibleDelta, Vector3 physicalDelta, Vector3 outward,
            float elapsed, float worldUnitsPerMetre, float contactOffset, bool assist)
        {
            if (elapsed <= 0f || Vector3.Dot(visibleDelta, outward) >= 0f)
                return false;
            float inward = -Vector3.Dot(physicalDelta, outward);
            float requiredTravel = StrikeSpeed * elapsed * worldUnitsPerMetre;
            float lightTravel = LightStrikeSpeed * elapsed * worldUnitsPerMetre;
            return inward > 0f && (inward >= lightTravel || physicalDelta.sqrMagnitude >= requiredTravel * requiredTravel ||
                (assist && inward >= contactOffset));
        }

        private static int CompareContacts(Contact a, Contact b)
        {
            int time = a.timeOfImpact.CompareTo(b.timeOfImpact);
            if (time != 0)
                return time;
            int assisted = a.assistedCleave.CompareTo(b.assistedCleave);
            return assisted != 0 ? assisted : a.distanceFromStrikeCenter.CompareTo(b.distanceFromStrikeCenter);
        }

        private static bool TryFindSceneryStrike(VRHeldMeshShape weapon, VRScenerySurface surface, Pose requested,
            Vector3 scale, bool pendingTouch, out Vector3 normal, out Vector3 point, out float fraction,
            out bool ready, out bool touching)
        {
            normal = point = default;
            fraction = 1f;
            ready = false;
            touching = false;
            Vector3 move = requested.position - previousWeaponPosition;
            Vector3 size = Vector3.Scale(activeStrikeBounds.size, scale);
            float width = Mathf.Min(Mathf.Abs(size.x), Mathf.Min(Mathf.Abs(size.y), Mathf.Abs(size.z)));
            float arc = Quaternion.Angle(previousWeaponRotation, requested.rotation) * Mathf.Deg2Rad * size.magnitude;
            int steps = Mathf.Clamp(Mathf.CeilToInt((move.magnitude + arc) / Mathf.Max(width * .5f, .001f)), 1, 18);
            bool eligibleTouch = pendingTouch;
            for (int step = 0; step <= steps; step++)
            {
                float t = (float)step / steps;
                var pose = new Pose(previousWeaponPosition + t * move,
                    Quaternion.Slerp(previousWeaponRotation, requested.rotation, t));
                bool wasTouching = touching;
                touching = weapon.Contacts(surface.Mesh, surface.Transform, pose, scale, out normal, out point, out ready);
                if (touching && !wasTouching)
                    eligibleTouch = step > 0 || pendingTouch;
                if (touching && eligibleTouch)
                {
                    // Resource faces have outward normals. Entering the
                    // surface deals damage. Leaving it only rearms the hit.
                    Vector3 local = Quaternion.Inverse(pose.rotation) * (point - pose.position);
                    Vector3 travelled = move + requested.rotation * local - previousWeaponRotation * local;
                    if (Vector3.Dot(normal, travelled) >= 0f)
                    {
                        // A corner can intersect multiple faces. Search for an
                        // entering face before rejecting the sampled contact.
                        Matrix4x4 toSurface = surface.Transform.worldToLocalMatrix;
                        Matrix4x4 fromSurface = Matrix4x4.TRS(pose.position, pose.rotation, Vector3.one).inverse *
                            surface.Transform.localToWorldMatrix;
                        var approach = new VRMeshSurfaceContact.SurfaceMotion(
                            toSurface * Matrix4x4.TRS(previousWeaponPosition, previousWeaponRotation, Vector3.one) * fromSurface,
                            toSurface * Matrix4x4.TRS(requested.position, requested.rotation, Vector3.one) * fromSurface);
                        if (!weapon.Contacts(surface.Mesh, surface.Transform, pose, scale,
                            out normal, out point, out ready, approach))
                            continue;
                    }
                    fraction = t;
                    return true;
                }
                if (!ready)
                    break;
            }
            return false;
        }

        private static void ReleaseClearedTargets(Bounds weapon, Vector3 position, Quaternion rotation,
            LayerMask targetMask, VRManager rig, Pose controller)
        {
            releasedTargets.Clear();
            foreach (var entry in hitLocks)
            {
                if (entry.Key == null)
                {
                    releasedTargets.Add(entry.Key);
                    continue;
                }
                HitLock hit = entry.Value;
                // Keep one hit per target through gaps between its colliders.
                if (!hit.withdrew && HasClearance(entry.Key, hit, weapon, position, rotation, targetMask))
                    hit.withdrew = hit.pullback.contactCollider == null || hit.pullback.HasWithdrawn(rig, controller, weapon, position, rotation);
                if (hit.stroke != stroke && hit.withdrew)
                    releasedTargets.Add(entry.Key);
            }
            foreach (Hitable target in releasedTargets)
                hitLocks.Remove(target);
        }

        private static bool HasClearance(Hitable target, HitLock hit, Bounds weapon, Vector3 position,
            Quaternion rotation, LayerMask targetMask)
        {
            Vector3 inward = -target.transform.TransformDirection(hit.outwardInTarget);
            Mesh strike = proxyCollider.sharedMesh;
            VRHeldMeshShape renderedWeapon = hit.pullback.renderedSurface && strike != null
                ? VRHeldMeshShape.For(strike, Application.dataPath) : null;
            foreach (Collider collider in hit.colliders)
            {
                if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy ||
                    collider.isTrigger || (targetMask.value & (1 << collider.gameObject.layer)) == 0)
                    continue;
                if (hit.pullback.expandedMobStrike)
                {
                    Transform other = collider.transform;
                    if (ContainsOverlap(collider, position, rotation, other.position, other.rotation, mobStrikeBox) ||
                        ContainsOverlap(collider, position + inward * collider.contactOffset, rotation,
                        other.position, other.rotation, mobStrikeBox))
                        return false;
                    continue;
                }
                if (renderedWeapon != null && VRScenerySurface.TryGet(collider, out VRScenerySurface scenery))
                {
                    // Once damage used the visible surface, give that same
                    // surface ownership of the clearance check as well.
                    if (scenery.Bounds.Intersects(weapon) &&
                        (renderedWeapon.Contacts(scenery.Mesh, scenery.Transform, new Pose(position, rotation),
                            previousWeaponScale, out _, out _, out _) ||
                        renderedWeapon.Contacts(scenery.Mesh, scenery.Transform,
                            new Pose(position + inward * collider.contactOffset, rotation),
                            previousWeaponScale, out _, out _, out _)))
                        return false;
                    continue;
                }
                Bounds bounds = collider.bounds;
                float margin = collider.contactOffset;
                bounds.Expand(margin * 2f);
                if (!bounds.Intersects(weapon))
                    continue;
                Transform pose = collider.transform;
                if (ContainsOverlap(collider, position, rotation, pose.position, pose.rotation) ||
                    ContainsOverlap(collider, position + inward * margin, rotation, pose.position, pose.rotation))
                    return false;
            }
            return true;
        }

        private static Vector3 EstimateSurfacePoint(Collider target, Vector3 point, Vector3 outward)
        {
            Bounds bounds = target.bounds;
            float rayLength = Vector3.Distance(point, bounds.center) + bounds.extents.magnitude;
            if (rayLength > 0f && outward.sqrMagnitude > 0f)
            {
                Ray ray = new Ray(point + outward * rayLength, -outward);
                if (target.Raycast(ray, out RaycastHit hit, 2f * rayLength))
                    return hit.point;
            }

            // Unity's closest-point query is defined for primitives and convex meshes.
            return IsConvexQueryShape(target) ? target.ClosestPoint(point) : bounds.ClosestPoint(point);
        }

        private static ColliderPose ReadPose(Collider collider)
        {
            return new ColliderPose
            {
                collider = collider,
                position = collider.transform.position,
                rotation = collider.transform.rotation,
                scale = collider.transform.lossyScale,
                bounds = collider.bounds
            };
        }

        private static Vector3 InversePosePoint(Vector3 point, Vector3 position,
            Quaternion rotation, Vector3 scale)
        {
            Vector3 unscaled = Quaternion.Inverse(rotation) * (point - position);
            return new Vector3(
                Mathf.Abs(scale.x) > Mathf.Epsilon ? unscaled.x / scale.x : 0f,
                Mathf.Abs(scale.y) > Mathf.Epsilon ? unscaled.y / scale.y : 0f,
                Mathf.Abs(scale.z) > Mathf.Epsilon ? unscaled.z / scale.z : 0f);
        }

        private static Vector3 TransformPosePoint(Vector3 localPoint, Vector3 position,
            Quaternion rotation, Vector3 scale)
        {
            return position + rotation * Vector3.Scale(localPoint, scale);
        }

        private static bool FindContactFraction(Collider target, ColliderPose? previousTarget,
            Vector3 currentPosition, Quaternion currentRotation, float weaponRadius, out float hitFraction,
            out Vector3 separationDirection, out float separationDistance, Collider expandedShape = null)
        {
            hitFraction = 1f;
            separationDirection = Vector3.zero;
            separationDistance = 0f;
            Vector3 weaponStartPosition = previousWeaponPosition;
            Quaternion weaponStartRotation = previousWeaponRotation;
            float angle = Quaternion.Angle(weaponStartRotation, currentRotation);
            float travelBound = Vector3.Distance(weaponStartPosition, currentPosition) + weaponRadius * angle * Mathf.Deg2Rad;
            Vector3 targetPosition = target.transform.position;
            Quaternion targetRotation = target.transform.rotation;
            Vector3 targetStartPosition = previousTarget?.position ?? targetPosition;
            Quaternion targetStartRotation = previousTarget?.rotation ?? targetRotation;
            // An overlap at the start is either sustained contact or an exit.
            // A hit requires the weapon to enter from a previous clear pose.
            if (ContainsOverlap(target, weaponStartPosition, weaponStartRotation, targetStartPosition, targetStartRotation, expandedShape))
                return false;
            float targetRadius = 0f;
            float targetAngle = 0f;
            if (previousTarget.HasValue)
            {
                ColliderPose oldTarget = previousTarget.Value;
                targetAngle = Quaternion.Angle(oldTarget.rotation, targetRotation);
                targetRadius = Mathf.Max(
                    Vector3.Distance(oldTarget.position, oldTarget.bounds.center) + oldTarget.bounds.extents.magnitude,
                    Vector3.Distance(targetPosition, target.bounds.center) + target.bounds.extents.magnitude);
                travelBound += Vector3.Distance(oldTarget.position, targetPosition) +
                    targetRadius * targetAngle * Mathf.Deg2Rad;
            }

            Vector3 targetSize = target.bounds.size;
            if (previousTarget.HasValue)
            {
                Vector3 oldSize = previousTarget.Value.bounds.size;
                targetSize = Vector3.Min(targetSize, oldSize);
            }
            float thinnestTargetDimension = Mathf.Min(targetSize.x, Mathf.Min(targetSize.y, targetSize.z));
            float sampleSpacing = target.contactOffset;
            if (sampleSpacing <= 0f && thinnestTargetDimension > 0f)
                sampleSpacing = thinnestTargetDimension;
            else if (thinnestTargetDimension > 0f)
                sampleSpacing = Mathf.Min(sampleSpacing, thinnestTargetDimension);
            if (sampleSpacing <= 0f || travelBound <= 0f)
                return ComputePenetrationAt(target, currentPosition, currentRotation,
                    targetPosition, targetRotation, out separationDirection, out separationDistance, expandedShape);

            // Derive subdivisions from this target's own bounds and contact offset.
            int subdivisions = Mathf.Clamp(Mathf.CeilToInt(Mathf.Min(
                travelBound / sampleSpacing, MaxSweepSubdivisions)), 1, MaxSweepSubdivisions);
            for (int step = 1; step <= subdivisions; step++)
            {
                float fraction = (float)step / subdivisions;
                Vector3 position = Vector3.Lerp(weaponStartPosition, currentPosition, fraction);
                Quaternion rotation = Quaternion.Slerp(weaponStartRotation, currentRotation, fraction);
                Vector3 targetSamplePosition = Vector3.Lerp(targetStartPosition, targetPosition, fraction);
                Quaternion targetSampleRotation = Quaternion.Slerp(targetStartRotation, targetRotation, fraction);
                Vector3 sampleSeparationDirection;
                float sampleSeparationDistance;
                if (ComputePenetrationAt(target, position, rotation,
                    targetSamplePosition, targetSampleRotation,
                    out sampleSeparationDirection, out sampleSeparationDistance, expandedShape))
                {
                    hitFraction = fraction;
                    separationDirection = sampleSeparationDirection;
                    separationDistance = sampleSeparationDistance;
                    return true;
                }
            }
            return false;
        }

        private static bool ComputePenetrationAt(Collider target, Vector3 position, Quaternion rotation,
            Vector3 targetPosition, Quaternion targetRotation,
            out Vector3 direction, out float distance, Collider expandedShape = null)
        {
            Collider weaponShape = expandedShape ??
                (CanUseExactMeshAgainst(target) ? (Collider)exactMeshProxyCollider : SolidWeaponShape(target));
            return Physics.ComputePenetration(
                weaponShape, position, rotation,
                target, targetPosition, targetRotation,
                out direction, out distance);
        }

        private static bool CanUseExactMeshAgainst(Collider target)
        {
            return exactMeshProxyCollider != null && exactMeshProxyCollider.enabled &&
                exactMeshProxyCollider.sharedMesh != null && IsConvexQueryShape(target);
        }

        private static bool ContainsOverlap(Collider target, Vector3 position, Quaternion rotation,
            Vector3 targetPosition, Quaternion targetRotation, Collider expandedShape = null)
        {
            // A solid target can be inside a strike head without overlapping
            // its triangle surface. The closed hull checks starting overlap
            // and rearm, while the detailed mesh checks the entry itself.
            return Physics.ComputePenetration(expandedShape ?? SolidWeaponShape(target), position, rotation,
                target, targetPosition, targetRotation, out _, out _);
        }

        private static Collider SolidWeaponShape(Collider target) =>
            (strikeBox.enabled && (!isRock || UseRockResourceBounds(target))) ? (Collider)strikeBox : proxyCollider;

        // A hand-sized Rock can clip a box-shaped resource at the edge of its
        // silhouette. Use the mounted mesh bounds for those contacts and their rearm.
        private static bool UseRockResourceBounds(Collider target) =>
            isRock && target is BoxCollider && target.gameObject.layer == LayerMask.NameToLayer("Object");

        private static bool IsConvexQueryShape(Collider target)
        {
            if (target is BoxCollider || target is SphereCollider || target is CapsuleCollider)
                return true;
            MeshCollider meshCollider = target as MeshCollider;
            return meshCollider != null && meshCollider.convex;
        }

        private static float SpendStrike(InventoryItem item)
        {
            // UseInventory.Awake initializes attackTime from the "Attack" clip.
            // Use() divides it by weapon speed and perk speed. Keep the striking
            // weapon's duration and apply the live perk rate as charge recovers.
            float clipSeconds = AttackTimeField?.GetValue(recoveryInventory) is float duration ? duration : 0f;
            float interval = VRMeleeRecovery.BaseInterval(clipSeconds, item.attackSpeed);
            if (interval == 0f && !recoveryTimingWarningLogged)
            {
                recoveryTimingWarningLogged = true;
                MuckVRPlugin.PluginLogger?.LogWarning("VR melee could not read a valid vanilla attack duration. Damage recovery is unavailable for that stroke.");
            }

            return recovery.Spend(Time.time, interval, PowerupInventory.Instance.GetAttackSpeedMultiplier(null));
        }

        private static void ResolveContacts(InventoryItem item, bool left)
        {
            int hitWeaponType = item.name == "Rock" ? 2 : 0;
            int resourceLayer = LayerMask.NameToLayer("Object");
            var feedback = new VRMeleeFeedback.Frame();

            for (int i = 0; i < contacts.Count; i++)
            {
                Contact contact = contacts[i];
                Hitable target = contact.hitable;
                if (target == null || contact.collider == null)
                    continue;
                if (contact.assistedCleave && !cleaveArmed)
                    continue;
                if (target is HitableActor && GameManager.gameSettings.friendlyFire == GameSettings.FriendlyFire.Off)
                    continue;
                if (hitLocks.TryGetValue(target, out HitLock locked))
                {
                    if (contact.assistedCleave || locked.assistedCleave ||
                        !locked.withdrew || locked.pullback.contactCollider != contact.collider)
                        continue;

                    // A rounded return can follow a genuine pullback without a frame-to-frame reversal.
                    hitLocks.Remove(target);
                    EndStroke();
                }
                if (attackHasHit && !attackStartedOnBuild && contact.isBuild)
                    break;
                // Multiple colliders on one target are one impact, including
                // targets that allow repeat hits in the stock camera query.
                var hit = new HitLock
                {
                    colliders = target.GetComponentsInChildren<Collider>(),
                    outwardInTarget = target.transform.InverseTransformDirection(contact.outward),
                    stroke = stroke,
                    pullback = contact.pullback,
                    assistedCleave = contact.assistedCleave
                };
                hitLocks.Add(target, hit);

                bool isResource = contact.collider.gameObject.layer == resourceLayer;
                if (isResource && (!(target is HitableResource resource) ||
                    !((item.type == resource.compatibleItem && item.tier >= resource.minTier) ||
                    resource.compatibleItem == InventoryItem.ItemType.Item)))
                {
                    // Muck's resource handler uses a zero-damage hit for its blocked cue.
                    target.Hit(0, item.sharpness, (int)HitEffect.Normal, contact.point, hitWeaponType);
                    continue;
                }

                bool firstHit = !attackHasHit;
                if (!contact.assistedCleave && IsHostileMob(target))
                    cleaveArmed = true;
                if (firstHit)
                {
                    strokeCharge = SpendStrike(item);
                    bool falling = !PlayerMovement.Instance.grounded && PlayerMovement.Instance.GetVelocity().y < 0f;
                    damageRoll = PowerupCalculations.Instance.GetDamageMultiplier(falling, contact.impactSpeed);
                    attackHasHit = true;
                    attackStartedOnBuild = contact.isBuild;
                }

                bool crit = damageRoll.crit;
                float multiplier = damageRoll.damageMultiplier * cleaveMultiplier;
                int baseDamage = isResource ? item.resourceDamage :
                    (item.tag == InventoryItem.ItemTag.Arrow ? 1 : item.attackDamage);
                int fullDamage;
                if (isResource)
                {
                    float resourceMultiplier = PowerupInventory.Instance.GetResourceMultiplier(null);
                    fullDamage = (int)(baseDamage * multiplier * resourceMultiplier);
                }
                else
                {
                    fullDamage = (int)(baseDamage * multiplier);

                    Mob mob = target.GetComponent<Mob>();
                    if (mob != null && mob.mobType != null && item.attackTypes != null && mob.mobType.weaknesses != null)
                    {
                        foreach (MobType.Weakness weakness in mob.mobType.weaknesses)
                        {
                            foreach (MobType.Weakness attackType in item.attackTypes)
                            {
                                if (attackType == weakness)
                                {
                                    crit = true;
                                    fullDamage *= 2;
                                }
                            }
                        }
                    }
                }

                HitEffect effect = damageRoll.sniped ? HitEffect.Big :
                    (crit ? HitEffect.Crit : (damageRoll.falling ? HitEffect.Falling : HitEffect.Normal));
                int cappedDamage = fullDamage;
                if (target is HitableMob hitMob && hitMob.maxFractionHit > 0f)
                    cappedDamage = Mathf.Min(fullDamage, (int)(hitMob.maxFractionHit * hitMob.maxHp));
                int damage = recovery.ScaleDamage(Mathf.Max(0, cappedDamage), strokeCharge);
                // Compare to the same swing's uncapped first hit, so fast taps
                // and later targets stay distinct even after damage perks stack.
                float nominalDamage = Mathf.Max(baseDamage, cleaveMultiplier > 0f ? fullDamage / cleaveMultiplier : 0f);
                bool localAudio = feedback.Add(target, contact.point, damage, nominalDamage, damage > 0 ? effect : HitEffect.Normal);
                if (damage > 0)
                {
                    target.Hit(damage, item.sharpness, (int)effect, contact.point, hitWeaponType);
                    if (damageRoll.lifesteal > 0f)
                    {
                        int fullHeal = Mathf.CeilToInt(fullDamage * damageRoll.lifesteal);
                        int heal = recovery.AccrueLifesteal(fullHeal, strokeCharge);
                        if (heal > 0)
                            PlayerStatus.Instance.Heal(heal);
                    }
                    if (crit && !juiceCountedThisStroke && PowerupInventory.Instance.GetAmount("Juice") > 0)
                    {
                        juiceCountedThisStroke = true;
                        if (recovery.AccrueJuice(strokeCharge))
                        {
                            PowerupInventory.Instance.StartJuice();
                            recovery.Advance(Time.time, PowerupInventory.Instance.GetAttackSpeedMultiplier(null));
                        }
                    }
                }
                else
                {
                    // Preserve the target's local impact cue without sending a
                    // zero-damage packet that could still interrupt its AI.
                    VRMeleeFeedback.SpawnLightImpact(target, contact.point, contact.outward, localAudio);
                }
                cleaveMultiplier *= 0.5f;
                if (!firstHit)
                    VRDiag.Info(DiagCat.Weapon, $"VR melee sweep: {item.name} hit {target.name} for {damage} " +
                        $"(stroke {stroke}, recovery {strokeCharge:P0}, target {target.GetId()}, assisted {contact.assistedCleave}).");

                if (firstHit)
                {
                    // Other players still get the attack cue. The local avatar
                    // and viewmodel do not play a flat-screen swing animation.
                    ClientSend.AnimationUpdate(OnlinePlayer.SharedAnimation.Attack, true);
                    VRDiag.Info(DiagCat.Weapon,
                        $"VR melee contact: {item.name} hit {target.name} for {damage} at {contact.impactSpeed:F2} game units/s " +
                        $"(stroke {stroke}, recovery {strokeCharge:P0}, target {target.GetId()})." +
                        (contact.followedSoftContact ? " The impact followed an initial light touch." : "") +
                        (contact.pullback.expandedMobStrike ? " Used the hostile NPC hitbox." : ""));
                    if (damage > 0 && damageRoll.sniped)
                        PowerupCalculations.Instance.HitEffect(PowerupCalculations.Instance.sniperSfx);
                    // Keep the stock pre-defense splash damage, scaled by the
                    // same recovery as the strike that produced it.
                    int hammerDamage = (int)(fullDamage * strokeCharge * damageRoll.hammerMultiplier);
                    if (damage > 0 && hammerDamage > 0)
                    {
                        const int effectId = 0;
                        PowerupCalculations.Instance.SpawnOnHitEffect(effectId, true, contact.point, hammerDamage);
                        ClientSend.SpawnEffect(effectId, contact.point);
                    }
                }
            }
            feedback.Play(left);
        }

        private static void LogProxyFailureOnce(InventoryItem item)
        {
            if (proxyFailureLogged)
                return;
            proxyFailureLogged = true;
            MuckVRPlugin.PluginLogger?.LogError(
                $"VR melee contact mesh unavailable for '{item.name}'. Camera-based melee was suppressed; no hit was sent.");
        }
    }

    [DefaultExecutionOrder(1100)]
    public sealed class VRMeleeCombatDriver : MonoBehaviour
    {
        private static int resolvedFrame = -1;

        private void LateUpdate()
        {
            if (resolvedFrame == Time.frameCount)
                return;
            resolvedFrame = Time.frameCount;
            VRMeleeCombat.CaptureContactFrame();
        }

        private void OnDisable()
        {
            VRMeleeCombat.ResetContactHistory();
            VRMeleeFeedback.Reset();
        }
    }
}
