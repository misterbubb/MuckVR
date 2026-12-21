using UnityEngine;
using System;
using System.Collections;
using Valve.VR;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Core VR rig.
    ///
    /// Rendering strategy: we do NOT clone the game camera. Cloning (CopyFrom) copies camera
    /// SETTINGS but not the COMPONENTS that give Muck its look (the PostProcessLayer that does
    /// color grading / tonemapping, plus its render command buffers). That made the headset
    /// render flat and washed-out compared to the desktop.
    ///
    /// Each frame we render the two headset eyes through Muck's main camera.
    /// The optional recording camera uses its own world and UI passes.
    ///
    /// World-space UI (layer 5) is drawn on top by two lightweight manual UI cameras so it isn't
    /// occluded by water/terrain.
    /// </summary>
    public class VRManager : MonoBehaviour
    {
        public static VRManager Instance;
        public Transform HMD;
        public Transform LeftController;
        public Transform RightController;
        public bool HeadTracked => HMD != null && IsPoseTracked(0) &&
            poses[0].eTrackingResult == ETrackingResult.Running_OK;
        public bool RightControllerTracked => IsPoseTracked(rightIndex) &&
            poses[rightIndex].eTrackingResult == ETrackingResult.Running_OK;
        internal bool LeftControllerTracked => IsPoseTracked(leftIndex) &&
            poses[leftIndex].eTrackingResult == ETrackingResult.Running_OK;
        internal int LeftDeviceIndex => leftIndex;
        internal int RightDeviceIndex => rightIndex;

        internal void GetControllerMotion(bool left, out Vector3 linear, out Vector3 angular)
        {
            linear = angular = Vector3.zero;
            if (!(left ? LeftControllerTracked : RightControllerTracked))
                return;

            TrackedDevicePose_t pose = poses[left ? leftIndex : rightIndex];
            HmdVector3_t velocity = pose.vVelocity;
            HmdVector3_t spin = pose.vAngularVelocity;
            Transform basis = (left ? LeftController : RightController)?.parent;
            if (basis == null)
                return;
            // The Z reflection flips a linear vector's Z and a rotation axis's X and Y.
            linear = basis.TransformVector(new Vector3(velocity.v0, velocity.v1, -velocity.v2));
            angular = basis.TransformDirection(new Vector3(-spin.v0, -spin.v1, spin.v2));
            if (float.IsNaN(linear.sqrMagnitude) || float.IsInfinity(linear.sqrMagnitude))
                linear = Vector3.zero;
            if (float.IsNaN(angular.sqrMagnitude) || float.IsInfinity(angular.sqrMagnitude))
                angular = Vector3.zero;
        }

        public float SnapTurnYaw = 0f;

        private CVRSystem vrSystem;
        private TrackedDevicePose_t[] poses = new TrackedDevicePose_t[64];
        private TrackedDevicePose_t[] renderPoses = new TrackedDevicePose_t[64];
        private TrackedDevicePose_t[] gamePoses = new TrackedDevicePose_t[64];

        // UI overlay cameras (UI layer only, drawn on top of the world into the eye textures).
        private Camera leftUICam, rightUICam;
        private RenderTexture leftTex, rightTex;
        private IntPtr leftEyeHandle;
        private uint recommendedEyeWidth, recommendedEyeHeight;
        private float requestedEyeScale, eyeQualityChangedAt;
        private int requestedEyeSamples;
        private bool eyeQualityPending, restoreFramePacing;
        private int desktopVSync, desktopFrameRate;
        internal bool ManagesFramePacing => restoreFramePacing;

        // Per-eye projection matrices and eye-to-head offsets (raw meters, HMD-local).
        private Matrix4x4 leftProj = Matrix4x4.identity, rightProj = Matrix4x4.identity;
        private float projNear = 0.05f, projFar = 1000f;
        private Vector3 leftEyeOffset = new Vector3(-0.032f, 0f, 0f);
        private Vector3 rightEyeOffset = new Vector3(0.032f, 0f, 0f);

        private const int UI_LAYER = 5;
        private ETextureType eyeTextureType = ETextureType.DirectX;
        private Camera cachedMainCamera;
        private int lastCameraSyncFrame = -1;
        private const int CAMERA_SYNC_INTERVAL = 60;
        private int renderSceneRevision;
        private readonly VRFrameTiming frameTiming = new VRFrameTiming();

        // The game camera's original render settings, captured when we adopt it. We make its
        // automatic render free (clearFlags=Nothing, cullingMask=0) so it doesn't redundantly
        // render a third full mono pass to the desktop - we drive both eyes manually and mirror
        // the left eye to the desktop window instead. These originals are reused for the manual
        // eye renders so they look exactly like the game intended.
        private int gameCullingMask = ~0;
        private CameraClearFlags gameClearFlags = CameraClearFlags.Skybox;
        private Color gameBackgroundColor = Color.black;
        private VRDesktopMirror desktopMirror;
        private MoveCamera.CameraState? desktopCameraState;
        private readonly VRSpectatorDiagnostic spectatorDiagnostic = new VRSpectatorDiagnostic();

        // Controller indices can change when devices reconnect.
        private int leftIndex = -1;
        private int rightIndex = -1;
        private bool eyeDiagLogged = false;
        private bool eyeRenderErrorLogged = false;

        private void Awake() { Instance = this; }

        internal void AttachOpenVR(CVRSystem system) => vrSystem = system;

        private void Start()
        {
            if (vrSystem == null)
                return;

            transform.localScale = Vector3.one * VRCalibration.Scale;

            eyeTextureType = GetTextureTypeForGfxApi();
            VRDiag.Info(DiagCat.Rig, $"[VR] Graphics API: {SystemInfo.graphicsDeviceType}, submitting as {eyeTextureType}");

            OpenVR.Compositor.SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
            ETrackedPropertyError frequencyError = ETrackedPropertyError.TrackedProp_Success;
            float refreshRate = vrSystem.GetFloatTrackedDeviceProperty(0, ETrackedDeviceProperty.Prop_DisplayFrequency_Float,
                ref frequencyError);
            if (frequencyError == ETrackedPropertyError.TrackedProp_Success)
                frameTiming.SetRefreshRate(refreshRate);

            // SetParent(transform, false) - worldPositionStays MUST be false so the children
            // inherit the rig's scale uniformly (see git history for the bug this fixes).
            HMD = new GameObject("HMD").transform;
            HMD.SetParent(transform, false);

            LeftController = new GameObject("LeftController").transform;
            LeftController.SetParent(transform, false);
            LeftController.gameObject.AddComponent<VRRenderModel>();

            RightController = new GameObject("RightController").transform;
            RightController.SetParent(transform, false);
            RightController.gameObject.AddComponent<VRRenderModel>();
            RightController.gameObject.AddComponent<VRLaserPointer>();  // Laser follows controller directly

            SetupCameras();
            StartFramePacing();
            PPController.Instance?.SetMotionBlur(false);
            StartCoroutine(RenderLoop());

            VRDiag.Info(DiagCat.Rig, "[VR] Initialization complete");
        }

        private IEnumerator RenderLoop()
        {
            var waitForEnd = new WaitForEndOfFrame();

            while (true)
            {
                if (vrSystem == null || OpenVR.Compositor == null)
                {
                    VRDiag.Warn(DiagCat.Rig, "[VR] Compositor lost; render loop suspended.");
                    yield break;
                }

                // Load freeze: no compositor sync, no pose updates, no camera adoption,
                // no rendering. See VRLoadFreeze for why.
                if (VRLoadFreeze.Active)
                {
                    frameTiming.Reset();
                    yield return waitForEnd;
                    continue;
                }

                int sceneRevision = renderSceneRevision;
                frameTiming.Begin();
                // Apply world scale live so it can be tuned via config without a restart.
                float ws = VRCalibration.Scale;
                if (!Mathf.Approximately(transform.localScale.x, ws))
                {
                    transform.localScale = Vector3.one * ws;
                }

                bool traceMenuFrame = traceMenuResume && framesUntilRender == 0;
                if (traceMenuFrame)
                {
                    if (refreshMenuEyeTargets)
                        RefreshMenuEyeTargets();
                    if (!tracedMenuPoseWait)
                        TraceMenuFrame("Waiting for compositor poses");
                }
                if (framesUntilRender == 0)
                    UpdateEyeQuality();
                long poseStart = frameTiming.Timestamp();
                EVRCompositorError poseResult = OpenVR.Compositor.WaitGetPoses(renderPoses, gamePoses);
                frameTiming.PoseWait = frameTiming.Elapsed(poseStart);
                if (traceMenuFrame && (!tracedMenuPoseWait || poseResult == EVRCompositorError.None))
                {
                    TraceMenuFrame($"Compositor poses returned ({poseResult})");
                    tracedMenuPoseWait = true;
                }
                if (poseResult == EVRCompositorError.None)
                    System.Array.Copy(renderPoses, poses, poses.Length);
                else
                    Array.Clear(poses, 0, poses.Length);

                if (HeadTracked)
                    UpdatePose(HMD, 0);

                // Periodically resync the main-camera reference + projections (scene changes
                // swap the main camera; the headset's recommended FOV/clip can also change).
                if (cachedMainCamera == null || Time.frameCount - lastCameraSyncFrame >= CAMERA_SYNC_INTERVAL)
                    SyncMainCamera();

                UpdateControllerPose(LeftController, ETrackedControllerRole.LeftHand, ref leftIndex);
                UpdateControllerPose(RightController, ETrackedControllerRole.RightHand, ref rightIndex);
                if (poseResult != EVRCompositorError.None)
                {
                    frameTiming.End(poseResult);
                    yield return waitForEnd;
                    continue;
                }

                // Render both eyes manually at end of frame, then submit.
                if (traceMenuFrame)
                    TraceMenuFrame("Waiting for Unity end of frame");
                yield return waitForEnd;
                if (sceneRevision == renderSceneRevision)
                {
                    RenderEyes(traceMenuFrame);
                    frameTiming.End(poseResult);
                }
            }
        }

        private void SetupCameras()
        {
            Camera main = Camera.main;
            if (main == null) return;

            vrSystem.GetRecommendedRenderTargetSize(ref recommendedEyeWidth, ref recommendedEyeHeight);
            ReadEyeQuality(out requestedEyeScale, out requestedEyeSamples);
            if (!ReplaceEyeTargets(EyeDescriptor(requestedEyeScale, requestedEyeSamples)) &&
                !ReplaceEyeTargets(EyeDescriptor(Mathf.Min(requestedEyeScale, .75f), 1)))
                return;

            AdoptMainCamera(main);
            leftUICam = CreateUICamera("LeftUICam", leftTex);
            rightUICam = CreateUICamera("RightUICam", rightTex);

            UpdateEyeTransforms();

            // Desktop window mirrors the left eye (the game camera no longer renders to screen).
            GameObject mirrorGo = new GameObject("VRDesktopMirror");
            mirrorGo.transform.SetParent(null, false);
            DontDestroyOnLoad(mirrorGo);
            desktopMirror = mirrorGo.AddComponent<VRDesktopMirror>();
            desktopMirror.source = leftTex;
            desktopMirror.Diagnostic = spectatorDiagnostic;
            desktopMirror.InitializeRecording(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "MuckVR_Logs"));

            VRDiag.Info(DiagCat.Rig, "[VR] Cameras ready (manual per-eye render and desktop output).");
        }

        private void StartFramePacing()
        {
            desktopVSync = QualitySettings.vSyncCount;
            desktopFrameRate = Application.targetFrameRate;
            restoreFramePacing = true;
            // WaitGetPoses already paces VR frames. A second frame cap ties them
            // to the desktop monitor refresh or to a separate Unity timer.
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }

        private static void ReadEyeQuality(out float scale, out int samples)
        {
            float configured = MuckVRPlugin.EyeRenderScale?.Value ?? 1f;
            scale = float.IsNaN(configured) ? 1f : Mathf.Clamp(configured, .5f, 2f);
            samples = MuckVRPlugin.EyeMSAA?.Value ?? 2;
            if (samples != 1 && samples != 2 && samples != 4 && samples != 8)
                samples = 2;
        }

        private RenderTextureDescriptor EyeDescriptor(float scale, int samples) => new RenderTextureDescriptor(
            Mathf.Max(256, Mathf.RoundToInt(recommendedEyeWidth * scale)),
            Mathf.Max(256, Mathf.RoundToInt(recommendedEyeHeight * scale)),
            RenderTextureFormat.ARGB32, 24) { msaaSamples = samples, useMipMap = false };

        private void UpdateEyeQuality()
        {
            if (leftTex == null || spectatorDiagnostic.Active)
                return;
            ReadEyeQuality(out float scale, out int samples);
            if (scale != requestedEyeScale || samples != requestedEyeSamples)
            {
                requestedEyeScale = scale;
                requestedEyeSamples = samples;
                eyeQualityChangedAt = Time.unscaledTime;
                eyeQualityPending = true;
            }
            if (!eyeQualityPending || Time.unscaledTime - eyeQualityChangedAt < .25f)
                return;

            eyeQualityPending = false;
            RenderTextureDescriptor descriptor = EyeDescriptor(scale, samples);
            if (leftTex.width != descriptor.width || leftTex.height != descriptor.height || leftTex.antiAliasing != descriptor.msaaSamples)
                ReplaceEyeTargets(descriptor);
        }

        private bool ReplaceEyeTargets(RenderTextureDescriptor descriptor, bool traceMenu = false)
        {
            var nextLeft = new RenderTexture(descriptor) { name = "MuckVR Left Eye" };
            var nextRight = new RenderTexture(descriptor) { name = "MuckVR Right Eye" };
            if (!nextLeft.Create() || !nextRight.Create())
            {
                Destroy(nextLeft);
                Destroy(nextRight);
                VRDiag.Warn(DiagCat.Rig, $"[VR] Could not allocate {descriptor.width}x{descriptor.height} eye textures at MSAA {descriptor.msaaSamples}.");
                return false;
            }

            RenderTexture oldLeft = leftTex, oldRight = rightTex;
            if (oldLeft != null || oldRight != null)
            {
                if (traceMenu)
                    TraceMenuFrame("Clearing the compositor's last world frame");
                OpenVR.Compositor?.ClearLastSubmittedFrame();
                if (traceMenu)
                    TraceMenuFrame("Compositor clear returned");
            }
            leftTex = nextLeft;
            rightTex = nextRight;
            InvalidateEyeHandles();
            if (leftUICam != null)
                leftUICam.targetTexture = leftTex;
            if (rightUICam != null)
                rightUICam.targetTexture = rightTex;
            if (desktopMirror != null)
                desktopMirror.source = leftTex;
            if (oldLeft != null)
                Destroy(oldLeft);
            if (oldRight != null)
                Destroy(oldRight);
            VRDiag.Info(DiagCat.Rig, $"[VR] Eye textures {leftTex.width}x{leftTex.height} (recommended {recommendedEyeWidth}x{recommendedEyeHeight}), MSAA {leftTex.antiAliasing}");
            return true;
        }

        internal void InvalidateEyeHandles() => leftEyeHandle = IntPtr.Zero;

        private void OnApplicationFocus(bool focused)
        {
            InvalidateEyeHandles();
            VRDiag.Info(DiagCat.Rig, $"[VR] Desktop window focus: {focused}.");
        }

        private void OnApplicationPause(bool paused) =>
            VRDiag.Info(DiagCat.Rig, $"[VR] Application paused: {paused}.");

        private void SyncMainCamera()
        {
            lastCameraSyncFrame = Time.frameCount;
            Camera main = Camera.main;
            if (main == null)
                return;
            if (main != cachedMainCamera)
            {
                AdoptMainCamera(main);
                VRDiag.Info(DiagCat.Rig, "[VR] Main camera changed, re-adopted.");
            }
            UpdateEyeTransforms();
        }

        /// <summary>
        /// Takes over the game's main camera: caches its render settings, then makes its automatic
        /// render free (clears nothing, culls everything) so it stops rendering a redundant third
        /// full pass to the desktop. The camera stays ENABLED so Camera.main keeps working for game
        /// logic; we drive both eyes manually and mirror the left eye to the desktop window.
        /// </summary>
        private void AdoptMainCamera(Camera cam)
        {
            if (cam == cachedMainCamera)
                return;
            RestoreMainCamera();
            cachedMainCamera = cam;
            desktopMirror?.StopRecording("The gameplay camera changed.");
            ResetDesktopFraming();
            gameCullingMask = cam.cullingMask;
            gameClearFlags = cam.clearFlags;
            gameBackgroundColor = cam.backgroundColor;

            cam.clearFlags = CameraClearFlags.Nothing;
            cam.cullingMask = 0;
        }

        private void RestoreMainCamera()
        {
            if (cachedMainCamera == null)
                return;
            cachedMainCamera.clearFlags = gameClearFlags;
            cachedMainCamera.cullingMask = gameCullingMask;
            cachedMainCamera.backgroundColor = gameBackgroundColor;
            cachedMainCamera.ResetProjectionMatrix();
            cachedMainCamera.ResetWorldToCameraMatrix();
        }

        /// <summary>
        /// A standalone, manually-driven camera that renders ONLY the UI layer into an eye texture,
        /// clearing depth first so world-space UI always draws on top. Not parented to the scaled
        /// rig (that would distort it); kept across scene loads; never auto-renders (we call Render()
        /// in the exact order we want, after the eye's world render).
        /// </summary>
        private Camera CreateUICamera(string name, RenderTexture tex)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(null, false);
            DontDestroyOnLoad(go);

            Camera cam = go.AddComponent<Camera>();
            cam.enabled = false;                        // manual Render() only
            cam.clearFlags = CameraClearFlags.Depth;    // keep the world color, clear depth
            cam.cullingMask = 1 << UI_LAYER;            // UI layer only
            cam.targetTexture = tex;
            cam.nearClipPlane = GetVRNearClip();
            cam.farClipPlane = cachedMainCamera != null ? cachedMainCamera.farClipPlane : 1000f;
            cam.allowHDR = false;
            cam.useOcclusionCulling = false;
            return cam;
        }

        private void RenderEyes(bool traceMenuFrame)
        {
            if (traceMenuFrame)
                TraceMenuFrame("Unity end of frame reached");
            if (VRLoadFreeze.Active) return;
            if (cachedMainCamera == null) SyncMainCamera();
            if (cachedMainCamera == null || HMD == null) return;

            // Render holiday: skip world rendering for a few frames after a scene load
            // while the spawn storm settles (terrain/grass/water initializing). The
            // compositor re-shows the last frame, so this is a brief freeze in-headset,
            // not a blackout. Both crashes so far died on the first world frames.
            if (framesUntilRender > 0)
            {
                framesUntilRender--;
                if (framesUntilRender == 0)
                {
                    VRDiag.Info(DiagCat.Rig, "[VR] Render holiday over - FIRST WORLD RENDER after scene load: BEGIN");
                    VRDiag.FlushNow();
                    firstRenderPending = true;
                }
                return;
            }

            try
            {
                if (!EnsureEyeResources())
                    return;
                Quaternion eyeRotation = HMD.rotation;
                long drawStart = frameTiming.Timestamp();
                RenderEye(leftTex, leftProj, leftEyeOffset, leftUICam, traceMenuFrame ? "Left" : null);
                RenderEye(rightTex, rightProj, rightEyeOffset, rightUICam, traceMenuFrame ? "Right" : null);
                frameTiming.Draw = frameTiming.Elapsed(drawStart);
                bool submitted = SubmitFrames(traceMenuFrame);
                if (traceMenuFrame)
                {
                    TraceMenuFrame("Headset frame path returned");
                    traceMenuResume = false;
                }
                if (submitted && firstRenderPending)
                {
                    firstRenderPending = false;
                    VRDiag.Info(DiagCat.Rig, "[VR] FIRST WORLD RENDER after scene load: COMPLETE (render path survived)");
                    VRDiag.FlushNow();
                }
                UpdateDesktopFraming(eyeRotation);
                if (desktopMirror != null)
                {
                    bool ready = MuckVRPlugin.DesktopView?.Value == VRDesktopView.Recording &&
                        submitted && HasSettledGameplayCamera() &&
                        UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameAfterLobby";
                    var recordingView = ready
                        ? new VRDesktopCamera.Frame(new Pose(HMD.position, eyeRotation), projNear, projFar,
                            gameCullingMask & ~(1 << UI_LAYER), 1 << UI_LAYER, MoveCamera.Instance.whatIsGround.value,
                            gameClearFlags, gameBackgroundColor) : default;
                    desktopMirror.UpdateRecording(leftEyeHandle, recordingView, ready);
                }
                if (spectatorDiagnostic.Active)
                    spectatorDiagnostic.AfterEyeFrame(Time.unscaledTime, leftTex, new Pose(HMD.position, eyeRotation),
                        projNear, projFar, gameCullingMask & ~(1 << UI_LAYER), 1 << UI_LAYER, gameClearFlags, gameBackgroundColor);
            }
            catch (System.Exception e)
            {
                desktopMirror?.StopRecording("The headset frame failed.");
                spectatorDiagnostic.Cancel("Headset frame failed: " + e.Message);
                // Scene transitions can briefly invalidate the camera; don't let it hard-crash.
                if (!eyeRenderErrorLogged)
                {
                    eyeRenderErrorLogged = true;
                    VRDiag.Warn(DiagCat.Rig, $"[VR] Eye render skipped: {e.Message}");
                }
            }
        }

        private int framesUntilRender;
        private bool firstRenderPending;
        private bool traceMenuResume;
        private bool tracedMenuPoseWait;
        private bool refreshMenuEyeTargets;
        private bool renderedWorld;

        private static void TraceMenuFrame(string stage)
        {
            VRDiag.Info(DiagCat.Rig, $"[VR Menu Resume] {stage}");
            VRDiag.FlushNow();
        }

        private void OnEnable()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoadedForRender;
        }
        private void OnDisable()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoadedForRender;
            spectatorDiagnostic.Cancel("VR rig disabled.");
            desktopMirror?.StopRecording("The VR rig was disabled.");
        }
        private void OnSceneLoadedForRender(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m)
        {
            renderSceneRevision++;
            lastCameraSyncFrame = Time.frameCount - CAMERA_SYNC_INTERVAL;
            frameTiming.Reset();
            spectatorDiagnostic.Cancel("Scene changed to " + s.name + ".");
            desktopMirror?.StopRecording("Scene changed to " + s.name + ".");
            InvalidateEyeHandles();
            int holiday = Mathf.Clamp(MuckVRPlugin.RenderHolidayFrames, 0, 300);
            framesUntilRender = holiday;
            firstRenderPending = holiday == 0;
            traceMenuResume = s.name == "Menu";
            tracedMenuPoseWait = false;
            refreshMenuEyeTargets = traceMenuResume && renderedWorld;
            if (traceMenuResume)
                renderedWorld = false;
            else if (s.name == "GameAfterLobby")
                renderedWorld = true;
            eyeRenderErrorLogged = false;
            ResetDesktopFraming();
            InGameSettle.Reset();
            VRLoadFreeze.OnSceneLoaded(s.name);
            VRDiag.Info(DiagCat.Rig, $"[VR] Scene '{s.name}' loaded - render holiday for {holiday} frames.");
            VRDiag.FlushNow();
        }

        /// <summary>
        /// Renders the world into one eye's texture through the real game camera, then draws UI on
        /// top. The camera's VIEW MATRIX is set directly at scale 1 (rather than nudging its
        /// transform) so the render is immune to whatever scale the game camera inherits from its
        /// parent - a non-1 inherited scale would otherwise both warp the world's apparent size and
        /// inflate view-space depth, making fog pile up far too close. World-scale "feel" still
        /// comes from the rig-scaled head translation and the eyeOffset * rigScale stereo offset.
        /// </summary>
        private void RenderEye(RenderTexture tex, Matrix4x4 proj, Vector3 eyeOffset, Camera uiCam, string tracedEye)
        {
            Camera cam = cachedMainCamera;
            if (cam == null || tex == null) return;

            float S = transform.localScale.x;
            Vector3 eyeWorldPos = HMD.position + HMD.rotation * (eyeOffset * S);
            Quaternion eyeRot = HMD.rotation;

            // Unity view matrix = (flip Z, since cameras look down -Z) * world->camera, scale 1.
            Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f))
                           * Matrix4x4.TRS(eyeWorldPos, eyeRot, Vector3.one).inverse;

            if (!eyeDiagLogged)
            {
                eyeDiagLogged = true;
                float fovY = proj.m11 != 0f ? 2f * Mathf.Atan(1f / proj.m11) * Mathf.Rad2Deg : 0f;
                VRDiag.Info(DiagCat.Rig,
                    $"[VR Eye] mainCam lossyScale={cam.transform.lossyScale:F4}, rigScale={S:F4}, " +
                    $"eyeFovY={fovY:F1}deg, fog={RenderSettings.fog} density={RenderSettings.fogDensity:F4} " +
                    $"mode={RenderSettings.fogMode}");
            }

            if (tracedEye != null)
                TraceMenuFrame($"{tracedEye} eye render setup");

            cam.clearFlags = gameClearFlags;
            cam.backgroundColor = gameBackgroundColor;
            cam.cullingMask = gameCullingMask & ~(1 << UI_LAYER);
            // Unity derives depth and fog constants from the clip plane properties.
            cam.nearClipPlane = projNear;
            cam.farClipPlane = projFar;
            cam.worldToCameraMatrix = view;
            cam.projectionMatrix = proj;
            cam.targetTexture = tex;
            if (tracedEye != null)
                TraceMenuFrame($"{tracedEye} eye world camera render");
            try
            {
                cam.Render();
            }
            finally
            {
                if (cam != null)
                {
                    cam.targetTexture = null;
                    cam.clearFlags = CameraClearFlags.Nothing;
                    cam.cullingMask = 0;
                    cam.ResetWorldToCameraMatrix();
                    cam.ResetProjectionMatrix();
                }
            }

            // --- UI on top, same view/projection, into the same texture ---
            if (uiCam != null)
            {
                uiCam.worldToCameraMatrix = view;
                uiCam.projectionMatrix = proj;
                if (tracedEye != null)
                    TraceMenuFrame($"{tracedEye} eye UI camera render");
                uiCam.Render();
            }
        }

        internal void ResetDesktopFraming()
        {
            desktopCameraState = null;
            if (desktopMirror != null)
                desktopMirror.ResetFraming();
        }

        internal string StartSpectatorDiagnostic(VRSpectatorDiagnostic.Stage stage)
        {
            if (spectatorDiagnostic.Active)
                return spectatorDiagnostic.Status;
            if (desktopMirror?.RecordingActive == true)
                return "Recording Camera Active";
            if (!D3D11DeviceStatus.Supported)
                return "Camera Test Requires Direct3D 11";
            if (desktopMirror == null || VRLoadFreeze.Active || framesUntilRender > 0 || !HasSettledGameplayCamera())
                return "Start a VR World First";

            spectatorDiagnostic.Begin(stage, System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "MuckVR_Logs"),
                Screen.width, Screen.height, MuckVRPlugin.DesktopFov.Value);
            return spectatorDiagnostic.Status;
        }

        private bool HasSettledGameplayCamera()
        {
            MoveCamera move = MoveCamera.Instance;
            return HeadTracked && move != null && cachedMainCamera != null && move.mainCam == cachedMainCamera && InGameSettle.Ready();
        }

        private void UpdateDesktopFraming(Quaternion eyeRotation)
        {
            if (desktopMirror == null)
                return;

            if (MuckVRPlugin.DesktopView?.Value == VRDesktopView.EyeMirror || !HasSettledGameplayCamera())
            {
                ResetDesktopFraming();
                return;
            }
            MoveCamera.CameraState state = MoveCamera.Instance.state;
            if (desktopCameraState != state)
            {
                desktopMirror.ResetFraming();
                desktopCameraState = state;
            }
            desktopMirror.PresentEye(leftProj, eyeRotation);
        }

        private void UpdateEyeTransforms()
        {
            if (vrSystem == null) return;

            float near = GetVRNearClip();
            float far = cachedMainCamera != null ? cachedMainCamera.farClipPlane
                      : (Camera.main != null ? Camera.main.farClipPlane : 1000f);
            projNear = near;
            projFar = far;

            // Build the eye projections from OpenVR's raw frustum tangents using Unity's own
            // PerspectiveOffCenter formula. We must NOT assign OpenVR's GetProjectionMatrix
            // directly: for DirectX it returns a D3D-convention matrix ([0,1] depth), but Unity
            // treats camera.projectionMatrix as OpenGL-convention and applies its own GPU
            // conversion on top - double-converting the depth. Geometry still draws, but the fog
            // shader then reads a garbage clip-space z and fogs the entire world to the horizon
            // color. A PerspectiveOffCenter matrix is the OpenGL convention Unity expects, so
            // depth (and therefore fog) comes out correct - identical to the desktop.
            leftProj = BuildEyeProjection(EVREye.Eye_Left, near, far);
            rightProj = BuildEyeProjection(EVREye.Eye_Right, near, far);

            if (leftUICam != null) { leftUICam.nearClipPlane = near; leftUICam.farClipPlane = far; }
            if (rightUICam != null) { rightUICam.nearClipPlane = near; rightUICam.farClipPlane = far; }

            var leftMat = vrSystem.GetEyeToHeadTransform(EVREye.Eye_Left);
            var rightMat = vrSystem.GetEyeToHeadTransform(EVREye.Eye_Right);

            if (Mathf.Abs(leftMat.m3) < 0.001f)
            {
                float ipd = 0.064f;
                leftEyeOffset = new Vector3(-ipd * 0.5f, 0f, 0f);
                rightEyeOffset = new Vector3(ipd * 0.5f, 0f, 0f);
            }
            else
            {
                leftEyeOffset = new Vector3(leftMat.m3, leftMat.m7, leftMat.m11);
                rightEyeOffset = new Vector3(rightMat.m3, rightMat.m7, rightMat.m11);
            }
        }

        /// <summary>
        /// Builds an OpenGL-convention off-center perspective projection for one eye directly from
        /// OpenVR's raw frustum tangents (left&lt;0, right&gt;0, top&lt;0, bottom&gt;0), exactly the
        /// way the SteamVR Unity plugin does. Building it directly - rather than flipping the
        /// tangents into a generic helper - keeps BOTH the y-scale and the y-shift correct; an
        /// inconsistent y-shift puts the image off-center against the lens and the compositor's
        /// distortion correction then warps it. Unity reads the rest (depth/fog) from this matrix
        /// plus the matching clip-plane properties set in RenderEye.
        /// </summary>
        private Matrix4x4 BuildEyeProjection(EVREye eye, float near, float far)
        {
            float l = 0f, r = 0f, t = 0f, b = 0f;
            vrSystem.GetProjectionRaw(eye, ref l, ref r, ref t, ref b);

            // Before tracking is ready GetProjectionRaw can return zeros; building a frustum from
            // that divides by zero -> a NaN matrix -> GPU crash. Fall back to a sane symmetric FOV.
            if (Mathf.Abs(r - l) < 1e-5f || Mathf.Abs(b - t) < 1e-5f)
            {
                float aspect = (leftTex != null && leftTex.height > 0)
                    ? (float)leftTex.width / leftTex.height : 1f;
                return Matrix4x4.Perspective(100f, aspect, near, far);
            }

            float idx = 1f / (r - l);
            float idy = 1f / (b - t);
            float idz = 1f / (far - near);

            Matrix4x4 m = new Matrix4x4();
            m[0, 0] = 2f * idx; m[0, 1] = 0f;       m[0, 2] = (r + l) * idx;       m[0, 3] = 0f;
            m[1, 0] = 0f;       m[1, 1] = 2f * idy; m[1, 2] = (b + t) * idy;       m[1, 3] = 0f;
            m[2, 0] = 0f;       m[2, 1] = 0f;       m[2, 2] = -(far + near) * idz; m[2, 3] = -2f * far * near * idz;
            m[3, 0] = 0f;       m[3, 1] = 0f;       m[3, 2] = -1f;                 m[3, 3] = 0f;
            return m;
        }

        private static float GetVRNearClip()
        {
            return Mathf.Clamp(MuckVRPlugin.VRNearClip, 0.01f, 0.5f);
        }

        private static ETextureType GetTextureTypeForGfxApi()
        {
            switch (SystemInfo.graphicsDeviceType)
            {
                case UnityEngine.Rendering.GraphicsDeviceType.Direct3D11:
                    return ETextureType.DirectX;
                case UnityEngine.Rendering.GraphicsDeviceType.Direct3D12:
                    return ETextureType.DirectX12;
                case UnityEngine.Rendering.GraphicsDeviceType.Vulkan:
                    return ETextureType.Vulkan;
                case UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore:
                case UnityEngine.Rendering.GraphicsDeviceType.OpenGLES2:
                case UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3:
                    return ETextureType.OpenGL;
                default:
                    VRDiag.Warn(DiagCat.Rig,
                        $"[VR] Unknown graphics API {SystemInfo.graphicsDeviceType}, falling back to DirectX submit");
                    return ETextureType.DirectX;
            }
        }

        private bool IsPoseTracked(int index)
        {
            return index >= 0 && index < poses.Length &&
                poses[index].bDeviceIsConnected && poses[index].bPoseIsValid;
        }

        private void UpdateControllerPose(Transform controller, ETrackedControllerRole role, ref int lastIndex)
        {
            uint index = vrSystem.GetTrackedDeviceIndexForControllerRole(role);
            if (index >= (uint)poses.Length || !poses[index].bDeviceIsConnected)
            {
                lastIndex = -1;
                return;
            }
            if (lastIndex != (int)index)
            {
                lastIndex = (int)index;
                controller.GetComponent<VRRenderModel>()?.SetDeviceIndex(index);
            }
            UpdatePose(controller, lastIndex);
        }

        private void UpdatePose(Transform t, int i)
        {
            if (!IsPoseTracked(i)) return;

            var pose = poses[i].mDeviceToAbsoluteTracking;
            var m = Matrix4x4.identity;

            // OpenVR (+Y up, -Z forward) -> Unity (+Y up, +Z forward): negate Z.
            m[0, 0] = pose.m0;  m[0, 1] = pose.m1;  m[0, 2] = -pose.m2;  m[0, 3] = pose.m3;
            m[1, 0] = pose.m4;  m[1, 1] = pose.m5;  m[1, 2] = -pose.m6;  m[1, 3] = pose.m7;
            m[2, 0] = -pose.m8; m[2, 1] = -pose.m9; m[2, 2] = pose.m10;  m[2, 3] = -pose.m11;

            t.localPosition = GetPosition(m);
            t.localRotation = GetRotation(m);
        }

        private static Quaternion GetRotation(Matrix4x4 matrix)
        {
            Quaternion q = new Quaternion();
            q.w = Mathf.Sqrt(Mathf.Max(0, 1 + matrix.m00 + matrix.m11 + matrix.m22)) / 2;
            q.x = Mathf.Sqrt(Mathf.Max(0, 1 + matrix.m00 - matrix.m11 - matrix.m22)) / 2;
            q.y = Mathf.Sqrt(Mathf.Max(0, 1 - matrix.m00 + matrix.m11 - matrix.m22)) / 2;
            q.z = Mathf.Sqrt(Mathf.Max(0, 1 - matrix.m00 - matrix.m11 + matrix.m22)) / 2;
            q.x = Mathf.Sign(matrix.m21 - matrix.m12) == 1 ? Mathf.Abs(q.x) : -Mathf.Abs(q.x);
            q.y = Mathf.Sign(matrix.m02 - matrix.m20) == 1 ? Mathf.Abs(q.y) : -Mathf.Abs(q.y);
            q.z = Mathf.Sign(matrix.m10 - matrix.m01) == 1 ? Mathf.Abs(q.z) : -Mathf.Abs(q.z);
            return q;
        }

        private static Vector3 GetPosition(Matrix4x4 matrix)
        {
            return new Vector3(matrix.m03, matrix.m13, matrix.m23);
        }

        private void RefreshMenuEyeTargets()
        {
            refreshMenuEyeTargets = false;
            if (leftTex == null || rightTex == null)
                return;
            TraceMenuFrame("Creating fresh menu eye textures");
            ReplaceEyeTargets(leftTex.descriptor, traceMenu: true);
        }

        private bool EnsureEyeResources()
        {
            if (leftTex == null || rightTex == null)
                return false;
            if (leftTex.IsCreated() && rightTex.IsCreated())
                return true;

            // A focus or graphics device change can release the backing resource.
            // Never let a recreated texture reach Submit with an old native handle.
            InvalidateEyeHandles();
            OpenVR.Compositor?.ClearLastSubmittedFrame();
            if (!leftTex.IsCreated()) leftTex.Create();
            if (!rightTex.IsCreated()) rightTex.Create();
            return false;
        }

        private bool SubmitFrames(bool traceMenuFrame)
        {
            if (traceMenuFrame)
                TraceMenuFrame("Checking eye textures before submit");
            if (OpenVR.Compositor == null || !EnsureEyeResources())
                return false;

            EColorSpace colorSpace = QualitySettings.activeColorSpace == ColorSpace.Linear
                ? EColorSpace.Linear
                : EColorSpace.Gamma;

            var bounds = new VRTextureBounds_t { uMin = 0f, uMax = 1f, vMin = 1f, vMax = 0f };
            // One lookup after both eye draws synchronizes Unity's rendering thread
            // before we submit to the compositor from the main thread. D3D11 can
            // reuse the other handle until its RenderTexture resource changes.
            if (traceMenuFrame)
                TraceMenuFrame("Getting native eye texture pointers");
            long textureStart = frameTiming.Timestamp();
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 || leftEyeHandle == IntPtr.Zero)
                leftEyeHandle = leftTex.GetNativeTexturePtr();
            var leftT = new Texture_t { handle = leftEyeHandle, eType = eyeTextureType, eColorSpace = colorSpace };
            var rightT = new Texture_t { handle = rightTex.GetNativeTexturePtr(), eType = eyeTextureType, eColorSpace = colorSpace };
            frameTiming.TextureSync = frameTiming.Elapsed(textureStart);
            if (leftT.handle == System.IntPtr.Zero || rightT.handle == System.IntPtr.Zero)
            {
                VRDiag.Verbose(DiagCat.Rig, "[VR] Null native texture pointer - skipping this frame's submit.");
                return false;
            }

            if (traceMenuFrame)
                TraceMenuFrame("Submitting left eye to SteamVR");
            long submitStart = frameTiming.Timestamp();
            EVRCompositorError leftResult = OpenVR.Compositor.Submit(EVREye.Eye_Left, ref leftT, ref bounds, EVRSubmitFlags.Submit_Default);
            frameTiming.SubmitLeft = frameTiming.Elapsed(submitStart);
            if (traceMenuFrame)
                TraceMenuFrame($"Left eye submit returned ({leftResult})");
            if (leftResult != EVRCompositorError.None)
            {
                if (leftResult == EVRCompositorError.InvalidTexture)
                    InvalidateEyeHandles();
                return false;
            }
            if (traceMenuFrame)
                TraceMenuFrame("Submitting right eye to SteamVR");
            submitStart = frameTiming.Timestamp();
            EVRCompositorError rightResult = OpenVR.Compositor.Submit(EVREye.Eye_Right, ref rightT, ref bounds, EVRSubmitFlags.Submit_Default);
            frameTiming.SubmitRight = frameTiming.Elapsed(submitStart);
            if (traceMenuFrame)
                TraceMenuFrame($"Right eye submit returned ({rightResult})");
            if (rightResult == EVRCompositorError.InvalidTexture)
                InvalidateEyeHandles();
            return rightResult == EVRCompositorError.None;
        }

        private void OnDestroy()
        {
            StopAllCoroutines();
            if (restoreFramePacing)
            {
                restoreFramePacing = false;
                QualitySettings.vSyncCount = desktopVSync;
                Application.targetFrameRate = desktopFrameRate;
            }

            // Hand the game camera back its normal rendering.
            RestoreMainCamera();

            if (desktopMirror != null) Destroy(desktopMirror.gameObject);
            if (leftUICam != null) Destroy(leftUICam.gameObject);
            if (rightUICam != null) Destroy(rightUICam.gameObject);

            if (leftTex != null) { leftTex.Release(); Destroy(leftTex); }
            if (rightTex != null) { rightTex.Release(); Destroy(rightTex); }
            if (vrSystem != null) OpenVR.Shutdown();
            if (Instance == this) Instance = null;
        }
    }
}
