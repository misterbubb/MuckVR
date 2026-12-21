using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal static class VRBowShot
    {
        // The stock projectile shaft widens into its arrowhead at this
        // mesh-local section, before the pointed tip at the mesh's far bound.
        private const float ArrowHeadBaseZ = 0.349569f;
        internal const float ShaftRadiusX = 0.00967478f;
        private static readonly int ShotObstacles = LayerMask.GetMask("Default", "Ground", "Object",
            "GroundAndObjectOnly", "PlayerAndObjectOnly");
        private static Collider[] obstacles = new Collider[8];
        private static readonly Action<Packet> SendReliable = (Action<Packet>)typeof(ClientSend).GetMethod("SendTCPData",
            BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(Packet) }, null)?.CreateDelegate(typeof(Action<Packet>));

        internal static bool IsStockArrow(InventoryItem item)
        {
            if (item == null || item.prefab == null || item.mesh == null || item.tag != InventoryItem.ItemTag.Arrow)
                return false;
            return item.mesh.vertexCount == 126 && item.mesh.subMeshCount == 1 && item.mesh.GetIndexCount(0) == 186 &&
                item.prefab.GetComponent<Arrow>() != null && item.prefab.GetComponent<Rigidbody>() != null &&
                item.prefab.GetComponent<Collider>() != null && item.prefab.GetComponent<Renderer>() != null;
        }

        internal static Vector3 ArrowTail(Mesh mesh)
        {
            Bounds bounds = mesh.bounds;
            return new Vector3(bounds.center.x, bounds.center.y, bounds.min.z);
        }

        internal static float ShaftLength(InventoryItem ammo) =>
            (ArrowHeadBaseZ - ArrowTail(ammo.mesh).z) * ammo.prefab.transform.localScale.z;

        internal static InventoryCell FindAmmo(InventoryUI inventory)
        {
            if (inventory == null)
                return null;
            if (HasAmmo(inventory.arrows))
                return inventory.arrows;
            if (inventory.cells != null)
                foreach (InventoryCell cell in inventory.cells)
                    if (HasAmmo(cell))
                        return cell;
            return null;
        }

        private static bool HasAmmo(InventoryCell cell) =>
            cell != null && cell.currentItem != null && cell.currentItem.amount > 0 && IsStockArrow(cell.currentItem);

        internal static float Strength(float draw, float attackRate)
        {
            // The stock Charge state is driven by AttackSpeed. Apply that
            // rate to partial physical draws while retaining exact zero and
            // full strength at the two authored endpoints.
            return draw <= 0f ? 0f : draw >= 1f ? 1f : 1f - Mathf.Pow(1f - draw, attackRate);
        }

        internal static float Force(float strength, float speed, float robin) => 100f * strength * speed * robin;
        internal static int Damage(float strength, int bowDamage, int arrowDamage, float robin) =>
            (int)(arrowDamage * (float)bowDamage * strength * robin);

        internal static Vector3 Spread(Vector3 direction, Vector3 up, int index, int count, float angle) =>
            Quaternion.AngleAxis((index - (count - 1) * .5f) * angle, up) * direction;

        internal static Vector3 ProjectileOrigin(Vector3 nock, Quaternion rotation, Vector3 scale, Vector3 tail) =>
            nock - rotation * Vector3.Scale(tail, scale);

        internal static int Fire(InventoryItem bow, InventoryCell cell, InventoryItem ammo, Vector3 nock,
            Vector3 direction, Vector3 up, float strength)
        {
            PlayerMovement player = PlayerMovement.Instance;
            if (player == null || bow == null || bow.bowComponent == null || cell == null ||
                ammo == null || cell.currentItem != ammo || ammo.amount <= 0 || strength <= 0f)
                return 0;

            int shotCount = Mathf.Min(bow.bowComponent.nArrows, ammo.amount);
            if (shotCount <= 0)
                return 0;
            float robin = PowerupInventory.Instance.GetRobinMultiplier(null);
            float force = Force(strength, bow.bowComponent.projectileSpeed, robin);
            int damage = Damage(strength, bow.attackDamage, ammo.attackDamage, robin);
            Vector3 playerVelocity = player.GetVelocity();
            Vector3 tail = ArrowTail(ammo.mesh);
            Vector3 scale = ammo.prefab.transform.localScale;
            Collider playerCollider = player.GetPlayerCollider();
            var spawnedColliders = new List<Collider>(shotCount);

            for (int i = 0; i < shotCount; i++)
            {
                Vector3 forward = Spread(direction, up, i, bow.bowComponent.nArrows, bow.bowComponent.angleDelta);
                float length = (ammo.mesh.bounds.max.z - tail.z) * scale.z;
                float radius = ShaftRadiusX * scale.x;
                if (ShotObstructed(nock, nock + forward * length, radius, player.transform))
                    continue;

                Quaternion rotation = Quaternion.LookRotation(forward, up);
                Vector3 origin = ProjectileOrigin(nock, rotation, scale, tail);
                GameObject projectile = Object.Instantiate(ammo.prefab, origin, rotation);
                projectile.GetComponent<Renderer>().material = ammo.material;
                Arrow arrow = projectile.GetComponent<Arrow>();
                arrow.damage = damage;
                arrow.fallingWhileShooting = !player.grounded && playerVelocity.y < 0f;
                arrow.speedWhileShooting = playerVelocity.magnitude;
                arrow.item = ammo;

                Collider collider = projectile.GetComponent<Collider>();
                if (playerCollider != null)
                    Physics.IgnoreCollision(collider, playerCollider);
                foreach (Collider other in spawnedColliders)
                    Physics.IgnoreCollision(collider, other);
                spawnedColliders.Add(collider);

                projectile.GetComponent<Rigidbody>().AddForce(forward * force);
                SendShot(origin, forward, force, ammo.id);
                ammo.amount--;
            }

            if (ammo.amount <= 0)
                cell.currentItem = null;
            if (spawnedColliders.Count > 0)
                cell.UpdateCell();
            return spawnedColliders.Count;
        }

        private static bool ShotObstructed(Vector3 tail, Vector3 tip, float radius, Transform player)
        {
            // Reject a projectile born through a wall on release. The drawn
            // arrow and bow always follow the player's grips.
            int count;
            while ((count = Physics.OverlapCapsuleNonAlloc(tail, tip, radius, obstacles, ShotObstacles,
                QueryTriggerInteraction.Ignore)) == obstacles.Length)
                Array.Resize(ref obstacles, obstacles.Length * 2);
            for (int i = 0; i < count; i++)
                if (!obstacles[i].transform.IsChildOf(player))
                    return true;
            return false;
        }

        private static void SendShot(Vector3 origin, Vector3 direction, float force, int ammo)
        {
            if (SendReliable == null)
            {
                ClientSend.ShootArrow(origin, direction, force, ammo);
                return;
            }

            // Match ClientSend.ShootArrow's stock fields and handler, using Muck's reliable transport once per arrow.
            try
            {
                using (var packet = new Packet((int)ClientPackets.shootArrow))
                {
                    packet.Write(origin);
                    packet.Write(direction);
                    packet.Write(force);
                    packet.Write(ammo);
                    SendReliable(packet);
                }
            }
            catch (Exception failure)
            {
                Debug.LogException(failure);
            }
        }
    }

    internal readonly struct VRBowDraw
    {
        public readonly Pose Bow;
        public readonly Vector3 Nock;
        public readonly Vector3 Aim;
        public readonly float Fraction;
        public readonly float PullDistance;

        private VRBowDraw(Pose bow, Vector3 nock, Vector3 aim, float fraction, float pullDistance)
        {
            Bow = bow;
            Nock = nock;
            Aim = aim;
            Fraction = fraction;
            PullDistance = pullDistance;
        }

        internal static Pose HeldPose(Pose grip, Vector3 aim, Vector3 up, VRBowShape shape, float scale,
            Vector3 palmNormal = default)
        {
            up = Vector3.ProjectOnPlane(up, aim);
            if (up.sqrMagnitude < 0.000001f)
                up = Vector3.ProjectOnPlane(grip.rotation * Vector3.right, aim);
            // Stock bows have limbs along +Z and shoot along -X.
            Quaternion rotation = Quaternion.LookRotation(up, Vector3.Cross(aim, up));
            Vector3 handle = grip.position;
            if (palmNormal != Vector3.zero)
                handle += palmNormal * (shape.HandleDepth(Quaternion.Inverse(rotation) * palmNormal) * scale);
            return new Pose(handle - rotation * (shape.GripCenter * scale), rotation);
        }

        internal static Vector3 WorldPoint(Pose pose, Vector3 local, float scale) =>
            pose.position + pose.rotation * (local * scale);

        internal static VRBowDraw Solve(Pose grip, Vector3 restAim, Vector3 limbUp, Vector3 pullPoint,
            VRBowShape shape, float scale, float arrowRadius, float shaftLength, Vector3 palmNormal = default)
        {
            Pose held = HeldPose(grip, restAim, limbUp, shape, scale, palmNormal);
            VRBowShape.Profile dimensions = shape.Dimensions;
            // Aiming uses the old arrow centerline even though the hand grips below it.
            Vector3 lineCenter = new Vector3(dimensions.ArrowRest.x, 0f, dimensions.ArrowRest.z);
            Vector3 toRest = WorldPoint(held, lineCenter, scale) - pullPoint;
            bool behindRest = Vector3.Dot(toRest, restAim) > 0f;
            Pose bow = behindRest ? HeldPose(grip, toRest.normalized, limbUp, shape, scale, palmNormal) : held;
            Vector3 restNock = WorldPoint(bow, dimensions.StringRest, scale);
            Vector3 arrowRest = WorldPoint(bow, dimensions.ArrowRest, scale) + bow.rotation * Vector3.up * arrowRadius;
            float brace = Vector3.Distance(restNock, arrowRest);
            float available = shaftLength - brace;
            Vector3 fromHand = arrowRest - pullPoint;
            float pull = Mathf.Clamp(fromHand.magnitude - brace, 0f, Mathf.Max(available, 0f));
            if (!behindRest || pull <= 0f || available <= 0f)
                return new VRBowDraw(bow, restNock, (arrowRest - restNock).normalized, 0f, 0f);

            Vector3 aim = fromHand.normalized;
            Vector3 nock = arrowRest - aim * (brace + pull);
            return new VRBowDraw(bow, nock, aim, pull / available, pull);
        }
    }
}
