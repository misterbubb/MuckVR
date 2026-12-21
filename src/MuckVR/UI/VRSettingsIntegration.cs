using System;
using HarmonyLib;
using MuckVR.Diagnostics;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MuckVR
{
    [HarmonyPatch(typeof(Settings), "Start")]
    internal static class VRSettingsIntegration
    {
        private const string VrPageName = "MuckVR Settings";

        private static void Postfix(Settings __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value)
                return;

            Button back = FindBackButton(__instance);
            if (back != null)
                back.onClick.AddListener(() => RestorePauseMenu(__instance.gameObject));

            if (TryAddTab(__instance))
                VRDiag.Info(DiagCat.UI, $"VR tab registered in {__instance.gameObject.scene.name} settings.");

            // These control stock mouse look and desktop rendering. The saved
            // values still apply when the game starts in desktop mode.
            HideDesktopRow(__instance.sens);
            HideDesktopRow(__instance.invertedHor);
            HideDesktopRow(__instance.invertedVer);
            HideDesktopRow(__instance.fov);
            HideDesktopRow(__instance.antiAliasing);
            HideDesktopRow(__instance.motionBlur);
            HideDesktopRow(__instance.vSync);
            HideDesktopRow(__instance.fpsLimit);
        }

        private static void HideDesktopRow(Setting setting)
        {
            if (setting != null)
                setting.gameObject.SetActive(false);
        }

        internal static bool TryAddTab(Settings settings)
        {
            TopNavigate navigation = settings.GetComponentInChildren<TopNavigate>(true);
            if (navigation == null || navigation.settingMenus == null || navigation.texts == null ||
                navigation.settingMenus.Length == 0 || navigation.settingMenus.Length != navigation.texts.Length ||
                settings.transform.Find(VrPageName) != null)
                return false;

            TextMeshProUGUI nativeLabel = navigation.texts[0];
            RectTransform pageTemplate = navigation.settingMenus[0] != null
                ? navigation.settingMenus[0].transform as RectTransform : null;
            Button template = nativeLabel != null ? nativeLabel.GetComponentInParent<Button>() : null;
            if (template == null || pageTemplate == null)
                return false;

            VRSettingsPanel panel = VRSettingsPanel.Create(settings, pageTemplate, VrPageName);
            if (panel == null)
                return false;

            RectTransform bar = template.transform.parent as RectTransform;
            RectTransform surround = bar != null ? bar.parent as RectTransform : null;
            HorizontalLayoutGroup layout = bar != null ? bar.GetComponent<HorizontalLayoutGroup>() : null;
            int index = navigation.settingMenus.Length;
            // Give the new tab another stock-width slot. Keeping the previous
            // width for all six forces Gameplay onto a second line.
            if (surround != null && layout != null && bar.rect.width > 0f)
            {
                float buttonsWidth = bar.rect.width - layout.padding.horizontal - layout.spacing * (index - 1);
                surround.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                    surround.rect.width + Mathf.Max(0f, buttonsWidth / index) + layout.spacing);
            }
            Button tab = UnityEngine.Object.Instantiate(template, template.transform.parent, false);
            tab.name = "VR Settings Tab";
            tab.transform.SetAsLastSibling();
            TextMeshProUGUI label = tab.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label == null)
            {
                UnityEngine.Object.Destroy(tab.gameObject);
                UnityEngine.Object.Destroy(panel.gameObject);
                return false;
            }
            label.text = "VR";
            label.color = navigation.idleColor;

            var pages = new GameObject[index + 1];
            var labels = new TextMeshProUGUI[index + 1];
            Array.Copy(navigation.settingMenus, pages, index);
            Array.Copy(navigation.texts, labels, index);
            pages[index] = panel.gameObject;
            labels[index] = label;
            foreach (TextMeshProUGUI tabLabel in labels)
                if (tabLabel != null)
                    tabLabel.enableWordWrapping = false;
            navigation.settingMenus = pages;
            navigation.texts = labels;

            // The cloned button carries the original persistent Select(0) event.
            // Replace the event so this stock tab skin selects only the new page.
            tab.onClick = new Button.ButtonClickedEvent();
            tab.onClick.AddListener(() => navigation.Select(index));
            LayoutRebuilder.MarkLayoutForRebuild(tab.transform.parent as RectTransform);
            return true;
        }

        private static Button FindBackButton(Settings settings)
        {
            return settings.backBtn != null ? settings.backBtn : settings.transform.Find("Back")?.GetComponent<Button>();
        }

        internal static bool TryReturnFromPauseSettings(OtherInput menus)
        {
            if (menus == null || !menus.paused || menus.settingsUi == null || !menus.settingsUi.activeInHierarchy)
                return false;

            Settings settings = menus.settingsUi.GetComponent<Settings>();
            Button back = settings != null ? FindBackButton(settings) : null;
            if (back == null)
                return false;
            back.onClick.Invoke();
            return true;
        }

        private static void RestorePauseMenu(GameObject settingsRoot)
        {
            OtherInput menus = OtherInput.Instance;
            if (menus == null || menus.settingsUi != settingsRoot || !menus.paused || menus.pauseUi == null ||
                settingsRoot.activeSelf || menus.pauseUi.activeSelf)
                return;

            // The installed pause settings Back has a missing second SetActive target.
            // The first action hides Settings. Complete that transition using its owner.
            menus.pauseUi.SetActive(true);
        }
    }
}
