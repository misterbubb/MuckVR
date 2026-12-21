using System;
using System.Collections.Generic;
using HarmonyLib;
using MuckVR.Diagnostics;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRLobbyAvatars : MonoBehaviour
    {
        private static readonly AccessTools.FieldRef<LobbyVisuals, Lobby> currentLobby =
            AccessTools.FieldRefAccess<LobbyVisuals, Lobby>("currentLobby");
        private static readonly AccessTools.FieldRef<LobbyVisuals, Dictionary<ulong, int>> memberSlots =
            AccessTools.FieldRefAccess<LobbyVisuals, Dictionary<ulong, int>>("steamToLobbyId");

        private readonly VRControllerGrip leftGrip = new VRControllerGrip();
        private readonly VRControllerGrip rightGrip = new VRControllerGrip();
        private Slot[] slots = Array.Empty<Slot>();
        private ulong[] owners = Array.Empty<ulong>();
        private LobbyVisuals view;
        private ulong lobbyId, localId;
        private float uncapturedHeight;
        private VRLobbyRelay relay;

        private void Update()
        {
            // Undo our previous visual overrides before this frame's stock animation.
            foreach (Slot slot in slots)
                slot.Rig?.BeforeAnimation();
        }

        private void LateUpdate()
        {
            LobbyVisuals active = LobbyVisuals.Instance;
            if (active == null || active.menuUi == null || active.menuUi.lobbyUi == null ||
                !active.menuUi.lobbyUi.activeInHierarchy || active.lobbyPlayers == null || SteamManager.Instance == null)
            {
                if (view != null || lobbyId != 0)
                    EndLobby();
                return;
            }

            Lobby lobby = currentLobby(active);
            ulong self = SteamManager.Instance.PlayerSteamId.Value;
            if (lobby.Id.Value == 0 || self == 0)
            {
                EndLobby();
                return;
            }

            if (view != active || lobbyId != lobby.Id.Value || localId != self || slots.Length != active.lobbyPlayers.Length)
                BeginLobby(active, lobby, self);

            VRLobbyPose local = CaptureLocal(active.menuUi.menuCam);
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            VRIndexFingerSample? leftFingers = input != null && rig != null && rig.LeftControllerTracked &&
                input.TryGetTrackedFingers(true, rig.LeftDeviceIndex, out var leftSample) ? leftSample : (VRIndexFingerSample?)null;
            VRIndexFingerSample? rightFingers = input != null && rig != null && rig.RightControllerTracked &&
                input.TryGetTrackedFingers(false, rig.RightDeviceIndex, out var rightSample) ? rightSample : (VRIndexFingerSample?)null;
            if (relay != null)
            {
                try
                {
                    relay.Tick(local, Time.unscaledTime);
                }
                catch (Exception exception)
                {
                    VRDiag.Warn(DiagCat.UI, $"[VR Lobby] Pose sharing stopped: {exception.Message}");
                    CloseRelay();
                }
            }

            Array.Clear(owners, 0, owners.Length);
            foreach (var member in memberSlots(active))
                if (member.Value >= 0 && member.Value < owners.Length)
                    owners[member.Value] = member.Key;

            for (int i = 0; i < slots.Length; i++)
            {
                GameObject actor = active.lobbyPlayers[i];
                ulong id = owners[i];
                Slot slot = slots[i];
                if (id == 0 || actor == null || !actor.activeInHierarchy)
                {
                    slot.Release();
                    continue;
                }
                if (slot.Owner != id || slot.Actor != actor)
                {
                    slot.Release();
                    slot.Owner = id;
                    slot.Actor = actor;
                }

                VRLobbyPose pose = id == localId ? local :
                    relay?.Sample(id, Time.unscaledTime, Time.unscaledDeltaTime) ?? default;
                if (pose.HasPose && slot.Rig == null && !slot.Unavailable)
                {
                    try
                    {
                        slot.Rig = VRLobbyArmRig.Bind(actor, Application.dataPath);
                        slot.Unavailable = slot.Rig == null;
                    }
                    catch (Exception exception)
                    {
                        slot.Unavailable = true;
                        VRDiag.Warn(DiagCat.Body, $"[VR Lobby] Slot {i + 1} kept its stock rig: {exception.Message}");
                    }
                }
                slot.Rig?.Apply(pose, id == localId ? leftFingers : null, id == localId ? rightFingers : null);
            }
        }

        private VRLobbyPose CaptureLocal(MenuCamera camera)
        {
            VRManager rig = VRManager.Instance;
            if (MuckVRPlugin.VREnabled?.Value != true || rig == null || !rig.HeadTracked || rig.HMD == null ||
                camera == null || camera.lobbyPos == null)
                return default;

            Quaternion reference = Quaternion.Euler(0f, camera.lobbyPos.eulerAngles.y, 0f);
            Quaternion inverse = Quaternion.Inverse(reference);
            Quaternion head = inverse * rig.HMD.rotation;
            float measured = MuckVRPlugin.StandingEyeHeight?.Value ?? 0f;
            if (uncapturedHeight <= 0f && ValidHeight(rig.HMD.localPosition.y))
                uncapturedHeight = rig.HMD.localPosition.y;
            float standing = ValidHeight(measured) ? measured : uncapturedHeight;
            if (!ValidHeight(standing))
                return new VRLobbyPose(default, default, head);

            float scale = rig.transform.lossyScale.x;
            Vector3 neutralHead = rig.HMD.position + Vector3.up * ((standing - rig.HMD.localPosition.y) * scale);
            VRInputManager input = VRInputManager.Instance;
            return new VRLobbyPose(
                CaptureHand(leftGrip, rig.LeftControllerTracked ? rig.LeftDeviceIndex : -1, rig.LeftController,
                    neutralHead, inverse, standing * scale, input?.LeftFingerCurl ?? Vector2.zero, input?.LeftThumbOnStick == true),
                CaptureHand(rightGrip, rig.RightControllerTracked ? rig.RightDeviceIndex : -1, rig.RightController,
                    neutralHead, inverse, standing * scale, input?.RightFingerCurl ?? Vector2.zero, input?.RightThumbOnStick == true), head);
        }

        private static bool ValidHeight(float value) => value > 0f && !float.IsInfinity(value);

        private static VRLobbyHand CaptureHand(VRControllerGrip reader, int index, Transform controller,
            Vector3 head, Quaternion inverseHeading, float height, Vector2 curl, bool thumb)
        {
            if (height <= 0f || !reader.TryGetWorldPose(index, controller, out Pose grip))
                return default;
            Pose relative = RelativeGrip(grip, head, inverseHeading, height);
            return VRLobbyPosePacket.IsUsable(relative) ? new VRLobbyHand(relative, curl, thumb) : default;
        }

        internal static Pose RelativeGrip(Pose grip, Vector3 head, Quaternion inverseHeading, float height) =>
            new Pose(inverseHeading * (grip.position - head) / height, inverseHeading * grip.rotation);

        private void BeginLobby(LobbyVisuals visuals, Lobby lobby, ulong self)
        {
            EndLobby();
            view = visuals;
            lobbyId = lobby.Id.Value;
            localId = self;
            slots = new Slot[visuals.lobbyPlayers.Length];
            owners = new ulong[slots.Length];
            for (int i = 0; i < slots.Length; i++)
                slots[i] = new Slot();

            if (!SteamClient.IsValid)
                return;
            relay = new VRLobbyRelay(lobby, self);
            try
            {
                relay.Start();
            }
            catch (Exception exception)
            {
                VRDiag.Warn(DiagCat.UI, $"[VR Lobby] Pose sharing unavailable: {exception.Message}");
                CloseRelay();
            }
        }

        private void CloseRelay()
        {
            var closing = relay;
            relay = null;
            try
            {
                closing?.Dispose();
            }
            catch (Exception exception)
            {
                VRDiag.Warn(DiagCat.UI, $"[VR Lobby] Relay cleanup failed: {exception.Message}");
            }
        }

        private void EndLobby()
        {
            CloseRelay();
            foreach (Slot slot in slots)
                slot.Release();
            slots = Array.Empty<Slot>();
            owners = Array.Empty<ulong>();
            view = null;
            lobbyId = localId = 0;
            uncapturedHeight = 0f;
        }

        private void OnDisable() => EndLobby();

        private sealed class Slot
        {
            internal GameObject Actor;
            internal ulong Owner;
            internal VRLobbyArmRig Rig;
            internal bool Unavailable;

            internal void Release()
            {
                Rig?.Dispose();
                Rig = null;
                Actor = null;
                Owner = 0;
                Unavailable = false;
            }
        }
    }
}
