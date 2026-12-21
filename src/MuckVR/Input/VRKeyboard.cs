using System;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using MuckVR.Diagnostics;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Valve.VR;

namespace MuckVR
{
    internal sealed class VRKeyboard : MonoBehaviour
    {
        private const uint DefaultLimit = 256;
        private const uint ChatLimit = 120;
        private static readonly uint EventSize = (uint)Marshal.SizeOf(typeof(VREvent_t));
        private static readonly Action<ChatBox> showChat = AccessTools.MethodDelegate<Action<ChatBox>>(AccessTools.Method(typeof(ChatBox), "ShowChat"));
        private static readonly Action<ChatBox> hideChat = AccessTools.MethodDelegate<Action<ChatBox>>(AccessTools.Method(typeof(ChatBox), "HideChat"));
        private static VRKeyboard instance;
        private TMP_InputField field;
        private ChatBox chat;
        private ulong overlayHandle, token;
        private uint maxChars;
        private bool keyboardOpen, awaitNeutral;

        internal static bool BlocksInput => instance != null && (instance.keyboardOpen || instance.awaitNeutral);

        private void OnEnable()
        {
            instance = this;
            VRPointerInputModule.OnUIClick += TryOpenFromPointer;
        }

        private void OnDisable()
        {
            VRPointerInputModule.OnUIClick -= TryOpenFromPointer;
            if (keyboardOpen)
                End(false);
            if (overlayHandle != 0)
                OpenVR.Overlay?.DestroyOverlay(overlayHandle);
            overlayHandle = 0;
            awaitNeutral = false;
            if (instance == this)
                instance = null;
        }

        private void TryOpenFromPointer(GameObject clicked)
        {
            TMP_InputField input = clicked.GetComponent<TMP_InputField>();
            if (input != null && input.IsInteractable() && !input.readOnly)
                TryOpen(input, null);
        }

        internal static void AddChatButton(OtherInput menu)
        {
            GameObject panel = menu.pauseUi;
            if (instance == null || MuckVRPlugin.VREnabled?.Value != true || panel == null ||
                panel.transform.Find("MuckVR Chat Button") != null || ChatBox.Instance?.inputField == null)
                return;
            Button native = VRWorldMap.FindTemplate(menu);
            if (native == null)
                return;
            Button button = VRWorldMap.MakeButton(native, panel.transform, "Chat", () => instance?.OpenChat(menu));
            button.name = "MuckVR Chat Button";
            Transform leave = panel.transform.Find("LeaveBtn");
            if (leave != null)
                button.transform.SetSiblingIndex(leave.GetSiblingIndex());
            LayoutRebuilder.MarkLayoutForRebuild((RectTransform)panel.transform);
        }

        private void OpenChat(OtherInput menu)
        {
            ChatBox activeChat = ChatBox.Instance;
            if (activeChat?.inputField == null || !menu.paused || !menu.pauseUi.activeInHierarchy)
                return;
            if (!TryOpen(activeChat.inputField, activeChat))
                return;
            menu.Unpause();
            activeChat.inputField.interactable = true;
            activeChat.typing = true;
            showChat(activeChat);
        }

        private bool TryOpen(TMP_InputField input, ChatBox source)
        {
            if (BlocksInput || MuckVRPlugin.VREnabled?.Value != true || !input.isActiveAndEnabled || VRLoadFreeze.Active)
                return false;
            CVROverlay overlay = OpenVR.Overlay;
            if (overlay == null)
                return false;
            if (overlayHandle == 0 && overlay.CreateOverlay("muckvr.text-input", "Muck VR Text Input", ref overlayHandle) != EVROverlayError.None)
                return false;

            maxChars = source != null ? ChatLimit : DefaultLimit;
            if (input.characterLimit > 0)
                maxChars = Math.Min(maxChars, (uint)input.characterLimit);
            bool password = input.inputType == TMP_InputField.InputType.Password;
            var mode = password ? EGamepadTextInputMode.k_EGamepadTextInputModePassword : EGamepadTextInputMode.k_EGamepadTextInputModeNormal;
            var lineMode = input.lineType == TMP_InputField.LineType.MultiLineNewline
                ? EGamepadTextInputLineMode.k_EGamepadTextInputLineModeMultipleLines : EGamepadTextInputLineMode.k_EGamepadTextInputLineModeSingleLine;
            string description = source != null ? "Chat" : (input.placeholder as TMP_Text)?.text;
            string existing = input.text;
            if (existing.Length > maxChars)
                existing = existing.Substring(0, (int)maxChars);
            EVROverlayError result = overlay.ShowKeyboardForOverlay(overlayHandle, (int)mode, (int)lineMode,
                (uint)EKeyboardFlags.KeyboardFlag_Modal, string.IsNullOrWhiteSpace(description) ? "Muck" : description,
                maxChars, existing, ++token);
            if (result != EVROverlayError.None)
            {
                VRDiag.Warn(DiagCat.UI, $"SteamVR keyboard unavailable ({result}).");
                return false;
            }

            field = input;
            chat = source;
            keyboardOpen = true;
            return true;
        }

        internal static bool Cancel()
        {
            if (instance == null || !instance.keyboardOpen)
                return false;
            instance.End(false);
            return true;
        }

        private void Update()
        {
            VRInputManager input = VRInputManager.Instance;
            if (awaitNeutral && input != null && !input.LeftTriggerPressed && !input.RightTriggerPressed &&
                !input.LeftGripPressed && !input.RightGripPressed && !input.GetButtonDown(EVRButtonId.k_EButton_A, true) &&
                !input.GetButtonDown(EVRButtonId.k_EButton_A, false) &&
                !input.GetButtonDown(EVRButtonId.k_EButton_ApplicationMenu, true) &&
                !input.GetButtonDown(EVRButtonId.k_EButton_ApplicationMenu, false) &&
                input.LeftTouchpad.sqrMagnitude < .04f && input.RightTouchpad.sqrMagnitude < .04f)
                awaitNeutral = false;
            if (!keyboardOpen)
                return;
            CVROverlay overlay = OpenVR.Overlay;
            if (overlay == null || field == null || !field.isActiveAndEnabled || VRLoadFreeze.Active || MuckVRPlugin.VREnabled?.Value != true)
            {
                End(false);
                return;
            }

            VREvent_t evt = default;
            bool done = false, closed = false;
            while (overlay.PollNextOverlayEvent(overlayHandle, ref evt, EventSize))
            {
                if (evt.data.keyboard.uUserValue != token)
                    continue;
                done |= evt.eventType == (uint)EVREventType.VREvent_KeyboardDone;
                closed |= evt.eventType == (uint)EVREventType.VREvent_KeyboardClosed;
            }
            if (done || closed)
                End(done);
        }

        private void End(bool commit)
        {
            string text = null;
            CVROverlay overlay = OpenVR.Overlay;
            if (commit && field != null && overlay != null)
            {
                uint capacity = maxChars * 4 + 1;
                var buffer = new StringBuilder((int)capacity);
                overlay.GetKeyboardText(buffer, capacity);
                text = buffer.ToString();
            }

            TMP_InputField target = field;
            ChatBox activeChat = chat;
            field = null;
            chat = null;
            keyboardOpen = false;
            awaitNeutral = true;
            overlay?.HideKeyboard();
            ApplyResult(target, activeChat, text);
        }

        internal static void ApplyResult(TMP_InputField target, ChatBox activeChat, string text)
        {
            if (target != null && text != null)
            {
                target.text = ClampText(target, text);
                if (activeChat == null)
                    target.onSubmit?.Invoke(target.text);
                else if (!string.IsNullOrWhiteSpace(target.text))
                    activeChat.SendMessage(target.text);
            }
            if (target != null)
                target.DeactivateInputField(true);
            if (activeChat != null)
            {
                activeChat.typing = false;
                activeChat.inputField.text = "";
                activeChat.inputField.interactable = false;
                if (string.IsNullOrWhiteSpace(text))
                    hideChat(activeChat);
            }
        }

        private static string ClampText(TMP_InputField target, string text)
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (target.lineType != TMP_InputField.LineType.MultiLineNewline)
                text = text.Replace("\n", "");
            int limit = target.characterLimit;
            if (limit <= 0 || text.Length <= limit)
                return text;
            if (char.IsHighSurrogate(text[limit - 1]))
                limit--;
            return text.Substring(0, limit);
        }

        [HarmonyPatch(typeof(ChatBox), "UserInput")]
        private static class ChatInputPatch
        {
            private static bool Prefix(ChatBox __instance) => instance == null || instance.chat != __instance;
        }
    }
}
