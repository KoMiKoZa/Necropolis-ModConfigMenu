using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using System;
using System.Collections;
using System.Collections.Generic;
using Necro.UI;
using HBS;
using HBS.Pooling;
using HarmonyLib;
using Necro;
using InControl;

namespace ModConfigMenu
{
    [BepInPlugin(GUID, NAME, VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        private const string GUID = "komikoza.necropolis.modconfigmenu";
        private const string NAME = "Necropolis Mod Config Menu";
        private const string VERSION = "1.0.2";

        public static Plugin Instance;
        public static ManualLogSource Log;
        private static bool mainMenuButtonAdded = false;
        private int frameCounter = 0;
        private static bool justClosedModlist = false;

        private static GameObject cachedMenuParent;
        private static GameObject mainMenuButtonLayout;
        private static GameObject modalDialogController;

        // Cached KeyCode array to avoid repeated enum enumeration during key capture
        private static readonly KeyCode[] allKeyCodes = (KeyCode[])System.Enum.GetValues(typeof(KeyCode));

        // Config options
        public static ConfigEntry<bool> enableLogging;
        private static ConfigEntry<bool> showUnsupportedTypes;
        private static ConfigEntry<bool> allowForbiddenKeys;

        // Color extracted from plugin name text for consistent UI coloring
        private static Color highlightColor = new Color(1f, 1f, 0f, 1f); // Default yellow fallback

        // UI Spacing Constants
        private const float SECTION_SPACER_HEIGHT = 30f;
        private const float MODAL_FONT_SCALE = 1.25f;
        private const float MENU_CHECK_INTERVAL = 1f;
        private const float MENU_CLOSE_DELAY = 0.1f;
        private const float ENSURE_EVENT_SYSTEM_DELAY = 0.2f;

        // Input Capture Constants
        private const int INPUT_DRAIN_FRAMES = 10;
        private const int BUTTON_RELEASE_WAIT_FRAMES = 5;
        private const int EXTRA_INPUT_DRAIN_FRAMES = 10;
        private const int INCONTROL_MAX_WAIT_FRAMES = 30;



        void Awake()
        {
            Instance = this;
            Log = Logger;

            // Setup config
            enableLogging = Config.Bind("General", "EnableLogging", false, "Enable debug logging to console");
            showUnsupportedTypes = Config.Bind("General", "ShowUnsupportedTypes", false, "Show unsupported config types (greyed out)");
            allowForbiddenKeys = Config.Bind("Advanced", "AllowForbiddenKeyRebind", false, "WARNING: Allows rebinding menu navigation keys. May break mod menu. Use at own risk.");

            // Show warning modal when user enables forbidden key bypass
            allowForbiddenKeys.SettingChanged += OnForbiddenKeysChanged;

            // Styled loading message
            Log.LogInfo("================================================");
            Log.LogInfo(string.Format("{0} v{1} loaded!", NAME, VERSION));
            Log.LogInfo("================================================");

            // Apply Harmony patches
            try
            {
                var harmony = new Harmony(GUID);
                harmony.PatchAll();
            }
            catch (Exception e)
            {
                LogError("Failed to apply Harmony patches: " + e.Message);
            }
        }

        void OnForbiddenKeysChanged(object sender, System.EventArgs args)
        {
            if (!allowForbiddenKeys.Value) return;
            if (Instance == null || Instance != this) return;

            ModalDialogController.CreateModal(
                "<color=" + ColorToHex(highlightColor) + ">WARNING: You have disabled the forbidden key protection.\n\nYou can now rebind menu navigation and default game action keys.\n\nThat may break everything.\n\nUse at your own risk!</color>",
                "Hard Lock Disabled",
                ModalDialogController.ModalType.GENERIC,
                null,
                new ModalButton("I understand", InputControlType.Action1)
            );

            StartCoroutine(FormatModalText());
        }

        void Update()
        {
            // Only check every 60 frames (~1 second at 60fps) to reduce spam
            frameCounter++;
            if (frameCounter < 60) return;
            frameCounter = 0;

            // Check if main menu button needs to be added
            GameObject buttonLayout = GameObject.Find("Start Screen/Main Menu Group/MainButtonLayout");
            if (buttonLayout != null && buttonLayout.activeInHierarchy)
            {
                if (buttonLayout.transform.Find("ModManager") == null)
                {
                    if (!mainMenuButtonAdded)
                    {
                        TryAddModButton();
                        mainMenuButtonAdded = true;
                    }
                }
                else
                {
                    // Button exists, mark as added
                    mainMenuButtonAdded = true;
                }
            }
            else
            {
                // Menu not visible, reset flag for next time
                mainMenuButtonAdded = false;
            }
        }

        void OnDestroy()
        {
            // Unsubscribe from events to prevent memory leaks
            if (allowForbiddenKeys != null)
            {
                allowForbiddenKeys.SettingChanged -= OnForbiddenKeysChanged;
            }

            // Cleanup static references
            if (modListMenu != null)
            {
                try
                {
                    Destroy(modListMenu.gameObject);
                }
                catch (Exception e)
                {
                    LogError("Failed to destroy modListMenu: " + e.Message);
                }
                modListMenu = null;
            }

            if (currentConfigMenu != null)
            {
                try
                {
                    Destroy(currentConfigMenu.gameObject);
                }
                catch (Exception e)
                {
                    LogError("Failed to destroy currentConfigMenu: " + e.Message);
                }
                currentConfigMenu = null;
            }

            // Clear cached references
            cachedMenuParent = null;
            mainMenuButtonLayout = null;
            modalDialogController = null;
            mainMenuButtonAdded = false;
            justClosedModlist = false;

            LogInfo("Mod Config Menu cleanup complete");
        }

        void TryAddModButton()
        {
            try
            {
                GameObject buttonLayout = GameObject.Find("Start Screen/Main Menu Group/MainButtonLayout");
                if (buttonLayout == null) return;

                Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
                if (mainMenu == null || mainMenu.buttonTemplate == null) return;

                Transform optionsBtn = buttonLayout.transform.Find("Options");
                if (optionsBtn == null) return;

                // Spawn clean button from template
                Button modButton = (Button)Instantiate(mainMenu.buttonTemplate, buttonLayout.transform);
                if (modButton == null)
                {
                    LogError("Failed to instantiate mod button");
                    return;
                }
                modButton.name = "ModManager";

                // Position after Restart, before Options
                Transform restartBtn = buttonLayout.transform.Find("Restart");
                if (restartBtn != null)
                {
                    int restartIndex = restartBtn.GetSiblingIndex();
                    modButton.transform.SetSiblingIndex(restartIndex + 1);
                }
                else
                {
                    // Fallback: position before Options
                    int optionsIndex = optionsBtn.GetSiblingIndex();
                    modButton.transform.SetSiblingIndex(optionsIndex);
                }

                // Destroy components that interfere with navigation
                Component menuEvent = modButton.GetComponent("MenuEvent");
                if (menuEvent != null) Destroy(menuEvent);

                Component prefabLink = modButton.GetComponent("PrefabLink");
                if (prefabLink != null) Destroy(prefabLink);

                // Copy transform parameters from Options button
                RectTransform modRect = modButton.GetComponent<RectTransform>();
                RectTransform optionsRect = optionsBtn.GetComponent<RectTransform>();
                CopyRectTransformProperties(optionsRect, modRect);

                Text btnText = modButton.GetComponentInChildren<Text>();
                if (btnText != null)
                {
                    btnText.text = "Mods";

                    // Destroy any component that might reset the text
                    Component localizedText = btnText.gameObject.GetComponent("LocalizedText");
                    if (localizedText != null) Destroy(localizedText);

                    Component textUpdater = btnText.gameObject.GetComponent("TextUpdater");
                    if (textUpdater != null) Destroy(textUpdater);
                }

                modButton.onClick.RemoveAllListeners();
                modButton.onClick.AddListener(ShowModList);

                LogInfo("Mod Config Menu button added to main menu");
            }
            catch (Exception e)
            {
                LogError("Failed to add mod button: " + e.Message);
            }
        }

        static MenuContainer modListMenu;
        static MenuContainer currentConfigMenu;
        static float savedModListScrollPosition = 1f; // Track modlist scroll position

        public static void ShowModList()
        {
            try
            {
                LogInfo("=== OPENING MOD CONFIG MENU ===");

                Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
                if (mainMenu == null)
                {
                    LogError("Menu_MainMenu not found!");
                    return;
                }

                // Hide MainButtonLayout ONLY if we're on main menu (not in-game)
                GameObject buttonLayout = mainMenuButtonLayout;
                if (buttonLayout == null)
                {
                    buttonLayout = GameObject.Find("Start Screen/Main Menu Group/MainButtonLayout");
                    mainMenuButtonLayout = buttonLayout;
                }
                if (buttonLayout != null && buttonLayout.activeInHierarchy)
                {
                    buttonLayout.SetActive(false);
                    LogInfo("MainButtonLayout hidden");
                }

                // Create menu if needed
                if (modListMenu == null)
                {
                    // Cache menu parent if not already cached
                    if (cachedMenuParent == null)
                    {
                        cachedMenuParent = GameObject.Find("Bootstrapper/Main Canvas/Screen Controller/Menu Container");
                    }

                    if (cachedMenuParent == null)
                    {
                        LogError("Menu Container parent not found!");
                        return;
                    }

                    // Spawn from template and set as SIBLING, not child
                    modListMenu = HBS.Pooling.PoolManager.Spawn(mainMenu.menuTemplate, cachedMenuParent.transform);
                    if (modListMenu == null)
                    {
                        LogError("Failed to spawn modListMenu from template!");
                        return;
                    }

                    modListMenu.name = "MenuContainer (MOD_MANAGER)";
                    modListMenu.header = "Mods";

                    // Disable temporarily to set transform before first render
                    modListMenu.gameObject.SetActive(false);

                    // Disable Animator to prevent animation from overriding position on first open
                    Animator animator = modListMenu.GetComponent<Animator>();
                    if (animator != null)
                    {
                        animator.enabled = false;
                    }

                    // Copy transform from existing OPTIONS menu container
                    MenuContainer optionsMenu = cachedMenuParent.GetComponentInChildren<MenuContainer>();
                    if (optionsMenu != null)
                    {
                        RectTransform modRect = modListMenu.GetComponent<RectTransform>();
                        RectTransform optionsRect = optionsMenu.GetComponent<RectTransform>();
                        CopyRectTransformProperties(optionsRect, modRect);
                    }
                    PopulateModList(modListMenu);

                    // Force layout rebuild while disabled
                    Canvas.ForceUpdateCanvases();

                    // Rebuild parent VerticalLayoutGroup
                    Transform parent = modListMenu.transform.parent;
                    if (parent != null)
                    {
                        VerticalLayoutGroup parentLayout = parent.GetComponent<VerticalLayoutGroup>();
                        if (parentLayout != null)
                        {
                            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)parentLayout.transform);
                        }
                    }

                    LayoutRebuilder.ForceRebuildLayoutImmediate(modListMenu.GetComponent<RectTransform>());

                    // Reset scroll position to top AFTER layout rebuild
                    ScrollRect scrollRect = modListMenu.GetComponentInChildren<ScrollRect>();
                    if (scrollRect != null)
                    {
                        scrollRect.verticalNormalizedPosition = 1f;
                    }

                    // DON'T call SetActive(true) - let OpenScreen handle activation
                }

                // Null check before using modListMenu
                if (modListMenu == null)
                {
                    LogError("modListMenu is null after creation attempt!");
                    return;
                }
                // Use ShowMainMenu pattern: CloseAll then OpenScreen with callback
                // DON'T use CloseAll if in-game - game's sub-menus just call OpenScreen

                // Check if we're in main menu or in-game
                bool isMainMenu = (buttonLayout != null && GameObject.Find("Start Screen") != null);

                if (isMainMenu)
                {
                    // Main menu: CloseAll then OpenScreen with callback
                    mainMenu.CloseAll();
                    justClosedModlist = true;  // Track that we're opening modlist
                    mainMenu.OpenScreen(modListMenu, new System.Action(RestoreMainMenu));
                }
                else
                {
                    // In-game: Just OpenScreen like game's Settings/Audio/Video sub-menus
                    mainMenu.OpenScreen(modListMenu, null);
                }

                // Re-enable animator AFTER OpenScreen call
                Animator modListAnimator = modListMenu.GetComponent<Animator>();
                if (modListAnimator != null) modListAnimator.enabled = true;

                // RESTORE saved scroll position if returning from config menu
                // Use coroutine to wait for menu to be fully activated
                if (Instance != null)
                {
                    Instance.StartCoroutine(RestoreModListScrollPosition());
                }

                LogInfo("Mod Config Menu opened");
            }
            catch (Exception e)
            {
                LogError("Error in ShowModList: " + e.Message);
            }
        }

        static IEnumerator RestoreModListScrollPosition()
        {
            // Wait for menu animation and activation
            yield return null;
            yield return null;

            if (modListMenu != null)
            {
                ScrollRect scrollRect = modListMenu.GetComponentInChildren<ScrollRect>();
                if (scrollRect != null)
                {
                    scrollRect.verticalNormalizedPosition = savedModListScrollPosition;
                    LogInfo("Restored modlist scroll position: " + savedModListScrollPosition);
                }
            }
        }

        // Helper method to close all mod menus gracefully
        // Called by Harmony patches when game UI (friend list, invites) is about to open
        public static void CloseAllModMenus()
        {
            try
            {
                Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
                if (mainMenu == null) return;

                // Close config menu if open
                if (currentConfigMenu != null && mainMenu.topMenuContainer == currentConfigMenu)
                {
                    mainMenu.CloseCurrent();
                    LogInfo("Closed config menu to prevent conflict with game UI");
                }

                // Close mod list if open
                if (modListMenu != null && mainMenu.topMenuContainer == modListMenu)
                {
                    mainMenu.CloseCurrent();
                    LogInfo("Closed mod list to prevent conflict with game UI");
                }
            }
            catch (Exception e)
            {
                LogError("Error in CloseAllModMenus: " + e.Message);
            }
        }

        // Helper to convert Color to hex string for markup tags
        static string ColorToHex(Color color)
        {
            int r = Mathf.RoundToInt(color.r * 255f);
            int g = Mathf.RoundToInt(color.g * 255f);
            int b = Mathf.RoundToInt(color.b * 255f);
            int a = Mathf.RoundToInt(color.a * 255f);
            return string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", r, g, b, a);
        }

        static void RestoreMainMenu()
        {
            // Called when menu stack empties - restore MainButtonLayout
            if (Menu_MainMenu.Instance != null && !Menu_MainMenu.Instance.HasActiveStack)
            {
                GameObject buttonLayout = GameObject.Find("Start Screen/Main Menu Group/MainButtonLayout");
                if (buttonLayout != null)
                {
                    buttonLayout.SetActive(true);
                    LogInfo("MainButtonLayout restored");

                    // Only select button if we actually just closed modlist
                    // This prevents unwanted selection when coming from other flows
                    if (justClosedModlist && Instance != null)
                    {
                        Instance.StartCoroutine(SelectFirstMainMenuButton());
                        justClosedModlist = false;
                    }
                }
            }
        }

        static IEnumerator SelectFirstMainMenuButton()
        {
            // Wait for button layout to be fully active
            yield return null;

            EventSystem eventSystem = EventSystem.current;
            GameObject buttonLayout = GameObject.Find("Start Screen/Main Menu Group/MainButtonLayout");

            if (eventSystem != null && buttonLayout != null && buttonLayout.activeInHierarchy)
            {
                Button firstButton = null;
                foreach (Transform child in buttonLayout.transform)
                {
                    Button btn = child.GetComponent<Button>();
                    if (btn != null && btn.isActiveAndEnabled && btn.interactable)
                    {
                        firstButton = btn;
                        break;
                    }
                }

                if (firstButton != null)
                {
                    eventSystem.SetSelectedGameObject(firstButton.gameObject);
                    LogInfo("Selected first main menu button: " + firstButton.name);
                }
            }
        }

        static void PopulateModList(MenuContainer menu)
        {
            if (menu == null)
            {
                LogError("PopulateModList called with null menu!");
                return;
            }

            Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
            if (mainMenu == null)
            {
                LogError("Menu_MainMenu.Instance is null!");
                return;
            }

            // Get all plugins directly
            List<PluginInfo> plugins = GetAllPlugins();
            LogInfo("Populating mod list with " + plugins.Count + " plugins...");

            foreach (PluginInfo pluginInfo in plugins)
            {
                PluginInfo capturedPlugin = pluginInfo;

                mainMenu.AddButtonMenuItem(
                    menu,
                    pluginInfo.Metadata.Name,
                    delegate { ShowConfigMenu(capturedPlugin); },
                    null,
                    null
                );
            }

            LogInfo("Mod list populated");

            // Setup loopable navigation for all mod buttons
            SetupLoopableNavigation(menu);
        }

        static List<PluginInfo> GetAllPlugins()
        {
            List<PluginInfo> plugins = new List<PluginInfo>();
            foreach (var kvp in BepInEx.Bootstrap.Chainloader.PluginInfos)
            {
                plugins.Add(kvp.Value);
            }
            return plugins;
        }

        static void ShowConfigMenu(PluginInfo pluginInfo)
        {
            try
            {
                if (pluginInfo == null)
                {
                    LogError("ShowConfigMenu called with null pluginInfo!");
                    return;
                }

                LogInfo("=== OPENING CONFIG FOR: " + pluginInfo.Metadata.Name + " ===");

                Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
                if (mainMenu == null)
                {
                    LogError("Menu_MainMenu.Instance is null!");
                    return;
                }

                // SAVE modListMenu scroll position before opening config
                if (modListMenu != null)
                {
                    ScrollRect modListScrollRect = modListMenu.GetComponentInChildren<ScrollRect>();
                    if (modListScrollRect != null)
                    {
                        savedModListScrollPosition = modListScrollRect.verticalNormalizedPosition;
                        LogInfo("Saved modlist scroll position: " + savedModListScrollPosition);
                    }
                }

                RectTransform configRect = null;

                // Destroy old menu if it exists
                if (currentConfigMenu != null)
                {
                    Destroy(currentConfigMenu.gameObject);
                    currentConfigMenu = null;
                }

                // Always create fresh menu
                if (cachedMenuParent == null)
                {
                    cachedMenuParent = GameObject.Find("Bootstrapper/Main Canvas/Screen Controller/Menu Container");
                }

                if (cachedMenuParent == null)
                {
                    LogError("Menu Container parent not found!");
                    return;
                }

                // Spawn from template and set as SIBLING
                currentConfigMenu = HBS.Pooling.PoolManager.Spawn(mainMenu.menuTemplate, cachedMenuParent.transform);
                if (currentConfigMenu == null)
                {
                    LogError("Failed to spawn currentConfigMenu from template!");
                    return;
                }
                currentConfigMenu.name = "MenuContainer (MOD_CONFIG)";

                // Disable temporarily to set transform before first render
                currentConfigMenu.gameObject.SetActive(false);

                // Disable Animator to prevent animation from overriding position on first open
                Animator animator = currentConfigMenu.GetComponent<Animator>();
                if (animator != null)
                {
                    animator.enabled = false;
                }

                // Copy transform from mod list menu (sizing only, not position)
                if (modListMenu != null)
                {
                    configRect = currentConfigMenu.GetComponent<RectTransform>();
                    RectTransform modListRect = modListMenu.GetComponent<RectTransform>();
                    if (configRect != null && modListRect != null)
                    {
                        // Copy sizing and anchors, but NOT position
                        configRect.sizeDelta = modListRect.sizeDelta;
                        configRect.anchorMin = modListRect.anchorMin;
                        configRect.anchorMax = modListRect.anchorMax;
                        configRect.pivot = modListRect.pivot;
                        configRect.localScale = modListRect.localScale;
                    }
                }

                // Populate while still disabled
                currentConfigMenu.header = pluginInfo.Metadata.Name;

                if (configRect == null) configRect = currentConfigMenu.GetComponent<RectTransform>();

                PopulateConfigMenu(currentConfigMenu, pluginInfo);

                // Only do expensive layout operations if menu has content
                // This prevents freeze on empty configs
                if (pluginInfo.Instance != null && pluginInfo.Instance.Config != null && pluginInfo.Instance.Config.Count > 0)
                {
                    // Force layout rebuild while disabled
                    Canvas.ForceUpdateCanvases();

                    // Rebuild parent VerticalLayoutGroup
                    Transform parent = currentConfigMenu.transform.parent;
                    if (parent != null)
                    {
                        VerticalLayoutGroup parentLayout = parent.GetComponent<VerticalLayoutGroup>();
                        if (parentLayout != null)
                        {
                            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)parentLayout.transform);
                        }
                    }

                    if (configRect != null)
                    {
                        LayoutRebuilder.ForceRebuildLayoutImmediate(configRect);
                    }
                }

                // Reset scroll position to top AFTER layout rebuild
                ScrollRect configScrollRect = currentConfigMenu.GetComponentInChildren<ScrollRect>();
                if (configScrollRect != null)
                {
                    configScrollRect.verticalNormalizedPosition = 1f;
                }

                // DON'T call SetActive(true) here - let OpenScreen handle activation
                // This prevents layout jump because parent layout already knows the size

                // Use game's navigation system - pushes onto stack
                mainMenu.OpenScreen(currentConfigMenu, null);

                // Re-enable animator immediately after OpenScreen
                Animator configAnimator = currentConfigMenu.GetComponent<Animator>();
                if (configAnimator != null)
                {
                    configAnimator.enabled = true;
                    LogInfo("Animator re-enabled");
                }

                LogInfo("Config menu opened");
            }
            catch (Exception e)
            {
                LogError("Error in ShowConfigMenu: " + e.Message);
            }
        }


        static void ShowResetConfirmation(PluginInfo pluginInfo)
        {
            if (pluginInfo == null) return;

            try
            {
                ModalDialogController.CreateModal(
                    "<color=" + ColorToHex(highlightColor) + ">Reset all settings for " + pluginInfo.Metadata.Name + " to their default values?</color>",
                    "Reset Configuration",
                    ModalDialogController.ModalType.GENERIC,
                    delegate(InputControlType buttonType)
                    {
                        if (buttonType == InputControlType.Action1)
                        {
                            // Confirmed - reset all configs and refresh in place
                            int resetCount = ResetConfigToDefaults(pluginInfo);

                            // Show success confirmation
                            ModalDialogController.CreateModal(
                                "<color=" + ColorToHex(highlightColor) + ">" + resetCount + " settings have been reset to their default values for " + pluginInfo.Metadata.Name + ".</color>",
                                "Settings Reset",
                                ModalDialogController.ModalType.GENERIC,
                                null,
                                new ModalButton("OK", InputControlType.Action1)
                            );

                            // Center and resize modal text
                            if (Instance != null)
                            {
                                Instance.StartCoroutine(FormatModalText());
                            }
                        }
                        // Action2 or anything else = cancelled, do nothing
                    },
                    new ModalButton("Confirm", InputControlType.Action1),
                    new ModalButton("Cancel", InputControlType.Action2)
                );

                // Center and resize modal text
                if (Instance != null)
                {
                    Instance.StartCoroutine(FormatModalText());
                }
            }
            catch (Exception e)
            {
                LogError("Error showing reset confirmation: " + e.Message);
            }
        }

        static int ResetConfigToDefaults(PluginInfo pluginInfo)
        {
            if (pluginInfo == null || pluginInfo.Instance == null || pluginInfo.Instance.Config == null)
            {
                LogError("Cannot reset config - invalid plugin info");
                return 0;
            }

            try
            {
                ConfigFile config = pluginInfo.Instance.Config;
                int resetCount = 0;

                foreach (var entry in config)
                {
                    ConfigEntryBase configEntry = entry.Value;
                    if (configEntry != null && configEntry.DefaultValue != null)
                    {
                        configEntry.BoxedValue = configEntry.DefaultValue;
                        resetCount++;
                    }
                }

                LogInfo("Reset " + resetCount + " settings to defaults for " + pluginInfo.Metadata.Name);

                // Refresh the menu contents in place without destroying/recreating
                RefreshConfigMenuInPlace(pluginInfo);

                return resetCount;
            }
            catch (Exception e)
            {
                LogError("Error resetting config: " + e.Message);
                return 0;
            }
        }

        static void RefreshConfigMenuInPlace(PluginInfo pluginInfo)
        {
            if (currentConfigMenu == null || pluginInfo == null)
            {
                return;
            }

            try
            {
                Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
                if (mainMenu == null)
                {
                    return;
                }

                // Clear all children (config items)
                for (int i = currentConfigMenu.transform.childCount - 1; i >= 0; i--)
                {
                    Transform child = currentConfigMenu.transform.GetChild(i);
                    Destroy(child.gameObject);
                }

                // Repopulate with fresh values (including reset button)
                PopulateConfigMenu(currentConfigMenu, pluginInfo);

                LogInfo("Config menu refreshed in place");
            }
            catch (Exception e)
            {
                LogError("Error refreshing config menu: " + e.Message);
            }
        }

        // Flag to track if rebind was cancelled via modal
        // Flag to track if rebind was cancelled
        static bool rebindCancelled = false;

        static void ShowKeyRebindModal(ConfigEntryBase configEntry, string keyName, PluginInfo pluginInfo)
        {
            if (configEntry == null || string.IsNullOrEmpty(keyName))
            {
                LogError("ShowKeyRebindModal called with invalid parameters!");
                return;
            }

            try
            {
                // Reset cancel flag
                rebindCancelled = false;

                // ISSUE 1 FIX: Plain text for rebind prompt - no color tags
                // Unity's ColorBlock provides visual feedback, color tags cause persistence
                SetButtonTextForRebind(currentConfigMenu, keyName, "[Press Any Key]");

                // Start capture immediately
                if (Instance != null)
                {
                    Instance.StartCoroutine(CaptureKeyWithModals(configEntry, keyName, pluginInfo));
                }
            }
            catch (Exception e)
            {
                LogError("Error starting rebind: " + e.Message);
            }
        }

        static void SetButtonTextForRebind(MenuContainer menu, string keyName, string newText)
        {
            if (menu == null || string.IsNullOrEmpty(keyName))
            {
                return;
            }

            foreach (Transform child in menu.transform)
            {
                Button btn = child.GetComponent<Button>();
                if (btn != null)
                {
                    Text btnText = btn.GetComponentInChildren<Text>();
                    if (btnText != null && btnText.text.Contains(keyName + ":"))
                    {
                        btnText.text = keyName + ": " + newText;
                        break;
                    }
                }
            }
        }

        static string GetFriendlyKeyName(KeyCode key)
        {
            // Handle None/unset specially
            if (key == KeyCode.None)
            {
                return "[Not Set]";
            }

            // Convert joystick buttons to friendly names
            string keyName;
            switch (key)
            {
                case KeyCode.JoystickButton0: keyName = "Button A / Cross"; break;
                case KeyCode.JoystickButton1: keyName = "Button B / Circle"; break;
                case KeyCode.JoystickButton2: keyName = "Button X / Square"; break;
                case KeyCode.JoystickButton3: keyName = "Button Y / Triangle"; break;
                case KeyCode.JoystickButton4: keyName = "Left Bumper / L1"; break;
                case KeyCode.JoystickButton5: keyName = "Right Bumper / R1"; break;
                case KeyCode.JoystickButton6: keyName = "Back / Select"; break;
                case KeyCode.JoystickButton7: keyName = "Start / Options"; break;
                case KeyCode.JoystickButton8: keyName = "Left Stick Click / L3"; break;
                case KeyCode.JoystickButton9: keyName = "Right Stick Click / R3"; break;
                case KeyCode.JoystickButton10: keyName = "Button 10"; break;
                case KeyCode.JoystickButton11: keyName = "Button 11"; break;
                case KeyCode.JoystickButton12: keyName = "Button 12"; break;
                case KeyCode.JoystickButton13: keyName = "Button 13"; break;
                case KeyCode.JoystickButton14: keyName = "Button 14"; break;
                case KeyCode.JoystickButton15: keyName = "Button 15"; break;
                case KeyCode.JoystickButton16: keyName = "Button 16"; break;
                case KeyCode.JoystickButton17: keyName = "Button 17"; break;
                case KeyCode.JoystickButton18: keyName = "Button 18"; break;
                case KeyCode.JoystickButton19: keyName = "Button 19"; break;

                // Keyboard modifiers
                case KeyCode.LeftShift: keyName = "Left Shift"; break;
                case KeyCode.RightShift: keyName = "Right Shift"; break;
                case KeyCode.LeftControl: keyName = "Left Ctrl"; break;
                case KeyCode.RightControl: keyName = "Right Ctrl"; break;
                case KeyCode.LeftAlt: keyName = "Left Alt"; break;
                case KeyCode.RightAlt: keyName = "Right Alt"; break;

                // Default: use the enum name
                default: keyName = key.ToString(); break;
            }

            // Wrap in square brackets
            return "[" + keyName + "]";
        }

        static bool IsCancelButtonHeld()
        {
            // Only Escape cancels - other buttons are captured normally
            return Input.GetKey(KeyCode.Escape);
        }

        static bool IsForbiddenKey(KeyCode key)
        {
            // Bypass if user enabled dangerous mode
            if (allowForbiddenKeys != null && allowForbiddenKeys.Value)
            {
                return false;
            }

            // Keys that break MCM navigation and modal dialogs
            // NOTE: Escape is handled separately in capture (always cancels rebind)
            switch (key)
            {
                // Modal dialog controls
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                case KeyCode.Space:

                // Menu navigation
                case KeyCode.LeftArrow:
                case KeyCode.RightArrow:
                case KeyCode.UpArrow:
                case KeyCode.DownArrow:
                case KeyCode.Tab:

                // Game action keys - Movement
                case KeyCode.W:
                case KeyCode.A:
                case KeyCode.S:
                case KeyCode.D:
                case KeyCode.V: // Sprint

                // Game action keys - Actions
                case KeyCode.Q: // Use Item
                case KeyCode.E: // Interact
                case KeyCode.R: // Inventory
                case KeyCode.I: // Inventory (alternate)
                case KeyCode.Alpha1: // Switch Weapons
                case KeyCode.Alpha2: // Switch Left Hand
                case KeyCode.Alpha3: // Cycle Items
                case KeyCode.Alpha4: // Cycle Items
                case KeyCode.LeftShift: // Heavy Attack
                case KeyCode.RightShift:
                case KeyCode.LeftControl: // Dodge
                case KeyCode.RightControl:

                // Mouse buttons
                case KeyCode.Mouse0: // Light Attack
                case KeyCode.Mouse1: // Heavy Attack

                // Joystick 1 buttons (standard gamepad)
                case KeyCode.JoystickButton0:  // A/Cross - confirm
                case KeyCode.JoystickButton1:  // B/Circle - cancel
                case KeyCode.JoystickButton2:  // X/Square - game action
                case KeyCode.JoystickButton3:  // Y/Triangle - game action
                case KeyCode.JoystickButton4:  // L1/LB - game action
                case KeyCode.JoystickButton5:  // R1/RB - game action
                case KeyCode.JoystickButton6:  // Back/Select - menu navigation
                case KeyCode.JoystickButton7:  // Start/Options - menu navigation
                case KeyCode.JoystickButton8:  // L3 - cancel button
                case KeyCode.JoystickButton9:  // R3 - cancel button
                case KeyCode.JoystickButton10: // D-Pad Up
                case KeyCode.JoystickButton11: // D-Pad Down
                case KeyCode.JoystickButton12: // D-Pad Left
                case KeyCode.JoystickButton13: // D-Pad Right
                case KeyCode.JoystickButton14: // Share/Menu button
                case KeyCode.JoystickButton15: // Guide/Home button
                case KeyCode.JoystickButton16: // Extra system button

                // Joystick 2 buttons (second controller)
                case KeyCode.Joystick2Button0:
                case KeyCode.Joystick2Button1:
                case KeyCode.Joystick2Button2:
                case KeyCode.Joystick2Button3:
                case KeyCode.Joystick2Button4:
                case KeyCode.Joystick2Button5:
                case KeyCode.Joystick2Button6:
                case KeyCode.Joystick2Button7:
                case KeyCode.Joystick2Button8:
                case KeyCode.Joystick2Button9:
                case KeyCode.Joystick2Button10:
                case KeyCode.Joystick2Button11:
                case KeyCode.Joystick2Button12:
                case KeyCode.Joystick2Button13:
                case KeyCode.Joystick2Button14:
                case KeyCode.Joystick2Button15:
                case KeyCode.Joystick2Button16:

                // Joystick 3-8 (additional controllers)
                case KeyCode.Joystick3Button0:
                case KeyCode.Joystick3Button1:
                case KeyCode.Joystick3Button2:
                case KeyCode.Joystick3Button3:
                case KeyCode.Joystick3Button4:
                case KeyCode.Joystick3Button5:
                case KeyCode.Joystick3Button6:
                case KeyCode.Joystick3Button7:
                case KeyCode.Joystick3Button8:
                case KeyCode.Joystick3Button9:
                case KeyCode.Joystick4Button0:
                case KeyCode.Joystick4Button1:
                case KeyCode.Joystick4Button2:
                case KeyCode.Joystick4Button3:
                case KeyCode.Joystick4Button4:
                case KeyCode.Joystick4Button5:
                case KeyCode.Joystick4Button6:
                case KeyCode.Joystick4Button7:
                case KeyCode.Joystick4Button8:
                case KeyCode.Joystick4Button9:
                case KeyCode.Joystick5Button0:
                case KeyCode.Joystick5Button1:
                case KeyCode.Joystick5Button2:
                case KeyCode.Joystick5Button3:
                case KeyCode.Joystick5Button4:
                case KeyCode.Joystick5Button5:
                case KeyCode.Joystick5Button6:
                case KeyCode.Joystick5Button7:
                case KeyCode.Joystick5Button8:
                case KeyCode.Joystick5Button9:
                case KeyCode.Joystick6Button0:
                case KeyCode.Joystick6Button1:
                case KeyCode.Joystick6Button2:
                case KeyCode.Joystick6Button3:
                case KeyCode.Joystick6Button4:
                case KeyCode.Joystick6Button5:
                case KeyCode.Joystick6Button6:
                case KeyCode.Joystick6Button7:
                case KeyCode.Joystick6Button8:
                case KeyCode.Joystick6Button9:
                case KeyCode.Joystick7Button0:
                case KeyCode.Joystick7Button1:
                case KeyCode.Joystick7Button2:
                case KeyCode.Joystick7Button3:
                case KeyCode.Joystick7Button4:
                case KeyCode.Joystick7Button5:
                case KeyCode.Joystick7Button6:
                case KeyCode.Joystick7Button7:
                case KeyCode.Joystick7Button8:
                case KeyCode.Joystick7Button9:
                case KeyCode.Joystick8Button0:
                case KeyCode.Joystick8Button1:
                case KeyCode.Joystick8Button2:
                case KeyCode.Joystick8Button3:
                case KeyCode.Joystick8Button4:
                case KeyCode.Joystick8Button5:
                case KeyCode.Joystick8Button6:
                case KeyCode.Joystick8Button7:
                case KeyCode.Joystick8Button8:
                case KeyCode.Joystick8Button9:

                    return true;

                default:
                    return false;
            }
        }

        static System.Collections.IEnumerator CaptureKeyWithModals(ConfigEntryBase configEntry, string keyName, PluginInfo pluginInfo)
        {
            if (configEntry == null || string.IsNullOrEmpty(keyName))
            {
                yield break;
            }

            LogInfo("Capturing input for: " + keyName);

            // Store old value for success message and restoring on failure
            KeyCode oldKey = (KeyCode)configEntry.BoxedValue;

            // Find the button to keep it highlighted
            Button rebindButton = null;
            Text buttonText = null;
            ColorBlock originalColorBlock = default(ColorBlock);
            Animator buttonAnimator = null;
            bool animatorWasEnabled = false;

            if (currentConfigMenu != null)
            {
                foreach (Transform child in currentConfigMenu.transform)
                {
                    Button btn = child.GetComponent<Button>();
                    if (btn != null)
                    {
                        Text text = btn.GetComponentInChildren<Text>();
                        if (text != null && text.text.Contains(keyName + ":"))
                        {
                            rebindButton = btn;
                            buttonText = text;
                            break;
                        }
                    }
                }
            }

            // Keep button highlighted during rebind
            if (rebindButton != null)
            {
                // Save original ColorBlock
                originalColorBlock = rebindButton.colors;

                // Set all states to white to keep button highlighted
                ColorBlock whiteBlock = rebindButton.colors;
                Color white = new Color(1f, 1f, 1f, 1f);
                whiteBlock.normalColor = white;
                whiteBlock.highlightedColor = white;
                whiteBlock.pressedColor = white;
                whiteBlock.disabledColor = white;
                whiteBlock.colorMultiplier = 1f;
                rebindButton.colors = whiteBlock;

                // Disable Animator to prevent color animations
                buttonAnimator = rebindButton.GetComponent<Animator>();
                if (buttonAnimator != null)
                {
                    animatorWasEnabled = buttonAnimator.enabled;
                    buttonAnimator.enabled = false;
                }
            }

            // Save and hide cursor (like original 1.0.0)
            bool originalCursorVisible = Cursor.visible;
            CursorLockMode originalLockState = Cursor.lockState;
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;

            // Disable entire EventSystem during capture
            // This prevents ICancelHandler.OnCancel from firing and closing menu
            EventSystem eventSystem = EventSystem.current;
            bool eventSystemWasEnabled = false;

            if (eventSystem != null)
            {
                eventSystemWasEnabled = eventSystem.enabled;
                eventSystem.enabled = false;
                LogInfo("EventSystem DISABLED for rebind capture");
            }
            else
            {
                LogInfo("Warning: Could not find EventSystem");
            }

            // Wait longer to ensure cancel button press is fully drained
            // This prevents the button that opened the modal from being captured
            for (int i = 0; i < INPUT_DRAIN_FRAMES; i++)
            {
                yield return null;
                if (rebindCancelled) yield break;
            }

            bool keyPressed = false;
            KeyCode capturedKey = KeyCode.None;

            // Capture key/button
            while (!keyPressed && !rebindCancelled)
            {
                // Check cancel keys FIRST, before iterating through all keycodes
                // Only Escape always cancels - other buttons go through IsForbiddenKey check
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    LogInfo("ESC pressed - cancelling rebind");
                    rebindCancelled = true;
                    break;
                }

                // Now check for actual key captures
                foreach (KeyCode keyCode in allKeyCodes)
                {
                    if (Input.GetKeyDown(keyCode))
                    {
                        // Skip None
                        if (keyCode == KeyCode.None)
                        {
                            continue;
                        }

                        // Skip cancel keys (already handled above)
                        if (keyCode == KeyCode.Escape ||
                            keyCode == KeyCode.JoystickButton6 ||
                            keyCode == KeyCode.JoystickButton7 ||
                            keyCode == KeyCode.JoystickButton8 ||
                            keyCode == KeyCode.JoystickButton9)
                        {
                            continue;
                        }

                        capturedKey = keyCode;
                        keyPressed = true;
                        LogInfo("Key captured: " + keyCode);
                        break;
                    }
                }

                // Exit loop if we captured something or cancelled
                if (keyPressed || rebindCancelled)
                {
                    break;
                }

                yield return null;
            }


            // Restore cursor
            Cursor.visible = originalCursorVisible;
            Cursor.lockState = originalLockState;

            // Restore button state (for both success and cancel)
            if (rebindButton != null)
            {
                rebindButton.colors = originalColorBlock;

                if (buttonAnimator != null)
                {
                    buttonAnimator.enabled = animatorWasEnabled;
                }

                // If cancelled, force button to look deselected
                if (rebindCancelled)
                {
                    // Force button back to normal visual state
                    rebindButton.OnDeselect(null);
                }
            }

            // If cancelled, wait for button release before restoring EventSystem
            if (rebindCancelled)
            {
                LogInfo("Capture cancelled - waiting for button release");

                // Wait for ALL cancel buttons to be fully released
                while (IsCancelButtonHeld())
                {
                    yield return null;
                }

                // Wait extra frames to ensure input is fully processed
                for (int i = 0; i < BUTTON_RELEASE_WAIT_FRAMES; i++)
                {
                    yield return null;
                }

                // CRITICAL: Extra delay to fully drain input events
                // Prevents Start/Circle button from reaching game's menu handlers
                for (int i = 0; i < EXTRA_INPUT_DRAIN_FRAMES; i++)
                {
                    yield return null;
                }

                // NEW: Also wait for InControl's Action2 to clear
                InputDevice activeDevice = InputManager.ActiveDevice;
                if (activeDevice != null)
                {
                    int maxWait = INCONTROL_MAX_WAIT_FRAMES; // Don't wait forever
                    while (maxWait > 0 && (activeDevice.Action2.WasPressed || activeDevice.Action2.IsPressed))
                    {
                        yield return null;
                        maxWait--;
                    }
                    LogInfo("InControl Action2 cleared");
                }

                LogInfo("Extra input drain delay complete");

                // NOW restore EventSystem after button fully released and drained
                if (eventSystem != null)
                {
                    eventSystem.enabled = eventSystemWasEnabled;
                    LogInfo("EventSystem restored after cancel");
                }

                // Restore original button text
                UpdateKeyButtonText(currentConfigMenu, keyName, oldKey);

                yield break;
            }

            // Normal path: restore EventSystem immediately
            if (eventSystem != null)
            {
                eventSystem.enabled = eventSystemWasEnabled;
                LogInfo("EventSystem restored");
            }

            LogInfo("Input captured: " + capturedKey);

            // Check if key is forbidden (used for modal/menu navigation)
            if (IsForbiddenKey(capturedKey))
            {
                // Forbidden key - restore original button text and show error
                UpdateKeyButtonText(currentConfigMenu, keyName, oldKey);

                // Deselect button to prevent auto-retrigger
                if (rebindButton != null && eventSystem != null)
                {
                    if (eventSystem.currentSelectedGameObject == rebindButton.gameObject)
                    {
                        eventSystem.SetSelectedGameObject(null);
                    }
                }

                ModalDialogController.CreateModal(
                    "<color=" + ColorToHex(highlightColor) + ">" + GetFriendlyKeyName(capturedKey) + " cannot be rebound.\n\nThis key is reserved for menu navigation.\n\nAdvanced users: Set 'AllowForbiddenKeyRebind' to true in Mod Config Menu settings to bypass this restriction.</color>",
                    "Reserved Key",
                    ModalDialogController.ModalType.GENERIC,
                    null,
                    new ModalButton("OK", InputControlType.Action1)
                );

                // Center and resize modal text
                if (Instance != null)
                {
                    Instance.StartCoroutine(FormatModalText());
                }

                yield break;
            }

            // Check if trying to rebind to the same key
            if (capturedKey == oldKey)
            {
                // Same key - restore original button text and show info
                UpdateKeyButtonText(currentConfigMenu, keyName, oldKey);

                // Deselect button to prevent auto-retrigger
                if (rebindButton != null && eventSystem != null)
                {
                    if (eventSystem.currentSelectedGameObject == rebindButton.gameObject)
                    {
                        eventSystem.SetSelectedGameObject(null);
                    }
                }

                ModalDialogController.CreateModal(
                    "<color=" + ColorToHex(highlightColor) + ">" + keyName + " is already bound to " + GetFriendlyKeyName(capturedKey) + ".</color>",
                    "Already Bound",
                    ModalDialogController.ModalType.GENERIC,
                    null,
                    new ModalButton("OK", InputControlType.Action1)
                );

                // Center and resize modal text
                if (Instance != null)
                {
                    Instance.StartCoroutine(FormatModalText());
                }

                yield break;
            }

            // Check for mod duplicate bindings
            string duplicateInfo = CheckForDuplicateKeybind(capturedKey, pluginInfo, configEntry);

            if (!string.IsNullOrEmpty(duplicateInfo))
            {
                // Duplicate found - restore original button text
                UpdateKeyButtonText(currentConfigMenu, keyName, oldKey);

                // Deselect button to prevent auto-retrigger
                if (rebindButton != null && eventSystem != null)
                {
                    if (eventSystem.currentSelectedGameObject == rebindButton.gameObject)
                    {
                        eventSystem.SetSelectedGameObject(null);
                    }
                }

                // BLOCK rebind with modal
                ModalDialogController.CreateModal(
                    "<color=" + ColorToHex(highlightColor) + ">" + GetFriendlyKeyName(capturedKey) + " is already bound to:\n" + duplicateInfo + "\n\nCannot rebind.</color>",
                    "Duplicate Binding",
                    ModalDialogController.ModalType.GENERIC,
                    null,
                    new ModalButton("OK", InputControlType.Action1)
                );

                // Center and resize modal text
                if (Instance != null)
                {
                    Instance.StartCoroutine(FormatModalText());
                }

                yield break;
            }

            // No conflicts - apply binding
            configEntry.BoxedValue = capturedKey;
            LogInfo(keyName + " rebound to: " + capturedKey);

            // Update button text to new key
            UpdateKeyButtonText(currentConfigMenu, keyName, capturedKey);

            // Deselect the rebind button to prevent auto-retrigger
            // After modal closes with Space/Enter, we don't want to trigger the button again
            if (rebindButton != null && eventSystem != null)
            {
                if (eventSystem.currentSelectedGameObject == rebindButton.gameObject)
                {
                    eventSystem.SetSelectedGameObject(null);
                }
            }

            // Build success message with gamepad note if applicable
            // Check if it's any joystick button (including Joystick2-8)
            string keyString = capturedKey.ToString();
            bool isGamepadButton = keyString.Contains("Joystick") && keyString.Contains("Button");
            string successMessage = keyName + " rebound:\n" + GetFriendlyKeyName(oldKey) + " → " + GetFriendlyKeyName(capturedKey);

            if (isGamepadButton)
            {
                successMessage += "\n\nNote: Button names may differ on non-standard controllers, but functionality works correctly.";
            }

            // Show success modal with old → new
            ModalDialogController.CreateModal(
                "<color=" + ColorToHex(highlightColor) + ">" + successMessage + "</color>",
                "Success",
                ModalDialogController.ModalType.GENERIC,
                null,
                new ModalButton("OK", InputControlType.Action1)
            );

            // Center and resize modal text
            if (Instance != null)
            {
                Instance.StartCoroutine(FormatModalText());
            }
        }

        static System.Collections.IEnumerator FormatModalText()
        {
            // Wait a frame for modal to be created
            yield return null;

            // Find the modal dialog
            GameObject modalObj = modalDialogController;
            if (modalObj == null)
            {
                modalObj = GameObject.Find("Bootstrapper/Main Canvas/Modal Dialog Controller");
                modalDialogController = modalObj;
            }
            if (modalObj != null)
            {
                // Find all Text components in the modal
                Text[] texts = modalObj.GetComponentsInChildren<Text>();
                foreach (Text text in texts)
                {
                    // Format the message text (skip title/button text)
                    if (text != null && (text.text.Contains("bound") || text.text.Contains("rebound") || text.text.Contains("Reset") || text.text.Contains("settings")))
                    {
                        // Center align the text
                        // Enable rich text support for color tags
                        text.supportRichText = true;
                        text.alignment = TextAnchor.MiddleCenter;

                        // Increase font size to 125%
                        int originalSize = text.fontSize;
                        text.fontSize = (int)(originalSize * MODAL_FONT_SCALE);

                        LogInfo("Formatted modal text: centered and increased font to " + text.fontSize);
                    }
                }
            }
        }

        static string CheckForDuplicateKeybind(KeyCode keyToCheck, PluginInfo currentPlugin, ConfigEntryBase currentEntry)
        {
            if (keyToCheck == KeyCode.None)
            {
                return null;
            }

            System.Text.StringBuilder duplicates = new System.Text.StringBuilder();

            // Scan all plugins
            foreach (var kvp in BepInEx.Bootstrap.Chainloader.PluginInfos)
            {
                PluginInfo plugin = kvp.Value;

                if (plugin == null || plugin.Instance == null || plugin.Instance.Config == null)
                {
                    continue;
                }

                // Check all config entries
                foreach (var entry in plugin.Instance.Config)
                {
                    ConfigEntryBase configEntry = entry.Value;

                    if (configEntry == null || configEntry.SettingType != typeof(KeyCode))
                    {
                        continue;
                    }

                    // Skip the entry we're currently rebinding
                    if (plugin == currentPlugin && configEntry == currentEntry)
                    {
                        continue;
                    }

                    // Check if this entry uses the same key
                    KeyCode existingKey = (KeyCode)configEntry.BoxedValue;
                    if (existingKey == keyToCheck)
                    {
                        duplicates.AppendLine("• " + configEntry.Definition.Key + " (" + plugin.Metadata.Name + ")");
                    }
                }
            }

            return duplicates.Length > 0 ? duplicates.ToString().TrimEnd() : null;
        }

        static void UpdateKeyButtonText(MenuContainer menu, string keyName, KeyCode newKey)
        {
            if (menu == null || string.IsNullOrEmpty(keyName))
            {
                return;
            }

            // Use plain text like v1.0.0 - no color tags
            // This prevents Unity's button ColorBlock from interfering
            string friendlyName = GetFriendlyKeyName(newKey);

            foreach (Transform child in menu.transform)
            {
                Button btn = child.GetComponent<Button>();
                if (btn != null)
                {
                    Text btnText = btn.GetComponentInChildren<Text>();
                    if (btnText != null && btnText.text.Contains(keyName + ":"))
                    {
                        // Set plain text - no color tags
                        btnText.text = keyName + ": " + friendlyName;
                        break;
                    }
                }
            }
        }


        static void CycleEnumValue(ConfigEntryBase configEntry, Array enumValues, MenuContainer menu, PluginInfo pluginInfo)
        {
            if (configEntry == null || enumValues == null || enumValues.Length == 0 || menu == null)
            {
                LogError("CycleEnumValue called with invalid parameters!");
                return;
            }

            // Get current index
            int currentIndex = Array.IndexOf(enumValues, configEntry.BoxedValue);

            // Validate bounds - if not found, start at 0
            if (currentIndex < 0)
            {
                LogError("Current enum value not found in array, resetting to first value");
                currentIndex = 0;
            }

            // Cycle to next value with bounds check
            int nextIndex = (currentIndex + 1) % enumValues.Length;
            configEntry.BoxedValue = enumValues.GetValue(nextIndex);

            LogInfo("Cycled " + configEntry.Definition.Key + " to: " + configEntry.BoxedValue);

            // Find the button and update its text directly - don't destroy menu
            string keyName = configEntry.Definition.Key;
            foreach (Transform child in menu.transform)
            {
                Button btn = child.GetComponent<Button>();
                if (btn != null)
                {
                    Text btnText = btn.GetComponentInChildren<Text>();
                    if (btnText != null && btnText.text.Contains(keyName))
                    {
                        btnText.text = keyName + ": " + configEntry.BoxedValue.ToString();
                        break;
                    }
                }
            }
        }

        static void PopulateConfigMenu(MenuContainer menu, PluginInfo pluginInfo)
        {
            if (menu == null || pluginInfo == null)
            {
                LogError("PopulateConfigMenu called with null parameters!");
                return;
            }

            LogInfo("Populating config menu for: " + pluginInfo.Metadata.Name);

            if (pluginInfo.Instance == null)
            {
                LogError("Plugin instance is null!");
                return;
            }

            Menu_MainMenu mainMenu = Menu_MainMenu.Instance;
            if (mainMenu == null)
            {
                LogError("Menu_MainMenu.Instance is null!");
                return;
            }

            ConfigFile config = pluginInfo.Instance.Config;
            if (config == null)
            {
                LogError("Config is null!");
                return;
            }

            // Add mod info as non-selectable text
            Text pluginNameText = mainMenu.AddTextMenuItem(menu, pluginInfo.Metadata.Name, true);
            if (pluginNameText != null)
            {
                Selectable[] selectables = pluginNameText.gameObject.GetComponents<Selectable>();
                foreach (Selectable sel in selectables)
                {
                    if (sel != null) sel.enabled = false;
                }
                Button btn = pluginNameText.gameObject.GetComponent<Button>();
                if (btn != null) btn.enabled = false;
            }

            Text versionText = mainMenu.AddTextMenuItem(menu, "Version: " + pluginInfo.Metadata.Version, false);
            if (versionText != null)
            {
                versionText.color = Color.gray;
                Selectable[] selectables = versionText.gameObject.GetComponents<Selectable>();
                foreach (Selectable sel in selectables)
                {
                    if (sel != null) sel.enabled = false;
                }
                Button btn = versionText.gameObject.GetComponent<Button>();
                if (btn != null) btn.enabled = false;
            }

            Text guidText = mainMenu.AddTextMenuItem(menu, pluginInfo.Metadata.GUID, false);
            if (guidText != null)
            {
                guidText.color = Color.gray;
                Selectable[] selectables = guidText.gameObject.GetComponents<Selectable>();
                foreach (Selectable sel in selectables)
                {
                    if (sel != null) sel.enabled = false;
                }
                Button btn = guidText.gameObject.GetComponent<Button>();
                if (btn != null) btn.enabled = false;
            }

            LogInfo("Added headers as non-selectable text");

            // Add Reset to Defaults button
            if (config.Count > 0)
            {
                PluginInfo capturedPluginForReset = pluginInfo;

                // Create button (no spacer before it)
                Button resetButton = mainMenu.AddButtonMenuItem(
                    menu,
                    "↺ Reset to Defaults",
                    delegate { ShowResetConfirmation(capturedPluginForReset); },
                    null,
                    null
                );

                if (resetButton != null)
                {
                    // Add visual spacer after Reset button
                    GameObject spacer = new GameObject("Spacer");
                    RectTransform spacerRect = spacer.AddComponent<RectTransform>();
                    spacerRect.SetParent(menu.transform);

                    // Position after reset button
                    int resetIndex = resetButton.transform.GetSiblingIndex();
                    spacerRect.SetSiblingIndex(resetIndex + 1);

                    // Set spacer height
                    LayoutElement spacerLayout = spacer.AddComponent<LayoutElement>();
                    spacerLayout.minHeight = SECTION_SPACER_HEIGHT;
                    spacerLayout.preferredHeight = SECTION_SPACER_HEIGHT;

                    LogInfo("Added spacer after Reset button");
                }
            }


            LogInfo("Config has " + config.Count + " entries");

            if (config.Count == 0)
            {
                Text noConfigText = mainMenu.AddTextMenuItem(menu, "This mod is loaded, but has no configuration options.", false);
                if (noConfigText != null)
                {
                    noConfigText.color = Color.gray;
                    noConfigText.fontStyle = FontStyle.Italic;
                }
            }
            else
            {
                foreach (var entry in config)
                {
                    ConfigDefinition definition = entry.Key;
                    ConfigEntryBase configEntry = entry.Value;

                    if (definition == null || configEntry == null)
                    {
                        LogError("Null config entry or definition found!");
                        continue;
                    }

                    LogInfo("  Adding: " + definition.Key + " (Type: " + configEntry.SettingType.Name + ")");

                    if (configEntry.SettingType == typeof(bool))
                    {
                        bool currentValue = (bool)configEntry.BoxedValue;
                        mainMenu.AddToggleMenuItem(
                            menu,
                            definition.Key,
                            currentValue,
                            delegate(bool val)
                            {
                                configEntry.BoxedValue = val;
                                LogInfo("Toggle " + definition.Key + " changed to: " + val);
                            }
                        );
                    }
                    else if (configEntry.SettingType == typeof(float))
                    {
                        float currentValue = (float)configEntry.BoxedValue;
                        float min = 0f;
                        float max = 100f;

                        // Get proper range from AcceptableValues if available
                        if (configEntry.Description.AcceptableValues != null)
                        {
                            AcceptableValueRange<float> floatRange = configEntry.Description.AcceptableValues as AcceptableValueRange<float>;
                            if (floatRange != null)
                            {
                                min = floatRange.MinValue;
                                max = floatRange.MaxValue;
                            }
                        }

                        // Clamp current value to valid range
                        currentValue = Mathf.Clamp(currentValue, min, max);

                        mainMenu.AddSliderMenuItem(
                            menu,
                            definition.Key + ": " + currentValue.ToString("0.##"),
                            min,
                            max,
                            currentValue,
                            delegate(float val)
                            {
                                // Clamp value to valid range before applying
                                val = Mathf.Clamp(val, min, max);
                                configEntry.BoxedValue = val;
                                LogInfo("Slider " + definition.Key + " changed to: " + val);

                                // Update value display text
                                UpdateSliderValueText(menu, definition.Key, val);
                            }
                        );
                    }
                    else if (configEntry.SettingType == typeof(int))
                    {
                        int currentValue = (int)configEntry.BoxedValue;
                        float min = 0f;
                        float max = 100f;

                        // Get proper range from AcceptableValues if available
                        if (configEntry.Description.AcceptableValues != null)
                        {
                            AcceptableValueRange<int> intRange = configEntry.Description.AcceptableValues as AcceptableValueRange<int>;
                            if (intRange != null)
                            {
                                min = intRange.MinValue;
                                max = intRange.MaxValue;
                            }
                        }

                        // Clamp current value to valid range
                        currentValue = Mathf.Clamp(currentValue, (int)min, (int)max);

                        mainMenu.AddSliderMenuItem(
                            menu,
                            definition.Key + ": " + currentValue.ToString(),
                            min,
                            max,
                            (float)currentValue,
                            delegate(float val)
                            {
                                // Clamp to valid range and convert to int
                                int intVal = Mathf.Clamp((int)val, (int)min, (int)max);
                                configEntry.BoxedValue = intVal;
                                LogInfo("Slider " + definition.Key + " changed to: " + intVal);

                                // Update value display text (int version)
                                UpdateSliderValueTextInt(menu, definition.Key, intVal);
                            }
                        );
                    }
                    else if (configEntry.SettingType == typeof(KeyCode))
                    {
                        KeyCode currentValue = (KeyCode)configEntry.BoxedValue;
                        ConfigEntryBase capturedEntry = configEntry;
                        PluginInfo capturedPlugin = pluginInfo;

                        // ISSUE 1 FIX: Create button with plain text - NO color tags
                        // Unity's ColorBlock handles visual feedback, color tags cause persistence bugs
                        mainMenu.AddButtonMenuItem(
                            menu,
                            definition.Key + ": " + GetFriendlyKeyName(currentValue),
                            delegate { ShowKeyRebindModal(capturedEntry, definition.Key, capturedPlugin); },
                            null,
                            null
                        );
                    }
                    else if (configEntry.SettingType.IsEnum)
                    {
                        // Enum support - cycle through values
                        Array enumValues = Enum.GetValues(configEntry.SettingType);

                        if (enumValues == null || enumValues.Length == 0)
                        {
                            LogError("Enum type has no values: " + configEntry.SettingType.Name);
                            continue;
                        }

                        string currentValue = configEntry.BoxedValue.ToString();
                        ConfigEntryBase capturedEntry = configEntry;
                        PluginInfo capturedPlugin = pluginInfo;

                        mainMenu.AddButtonMenuItem(
                            menu,
                            definition.Key + ": " + currentValue,
                            delegate { CycleEnumValue(capturedEntry, enumValues, menu, capturedPlugin); },
                            null,
                            null
                        );
                    }
                    else if (configEntry.SettingType == typeof(string))
                    {
                        // String type - show value if ShowUnsupportedTypes is enabled
                        if (showUnsupportedTypes.Value)
                        {
                            string stringValue = (string)configEntry.BoxedValue;
                            if (string.IsNullOrEmpty(stringValue))
                            {
                                stringValue = "(empty)";
                            }

                            Text stringText = mainMenu.AddTextMenuItem(
                                menu,
                                definition.Key + ": " + stringValue,
                                false
                            );
                            if (stringText != null)
                            {
                                stringText.color = Color.gray;
                            }
                        }
                    }
                    else
                    {
                        // Other unsupported types
                        if (showUnsupportedTypes.Value)
                        {
                            string typeLabel = configEntry.SettingType.Name;
                            Text unsupportedText = mainMenu.AddTextMenuItem(
                                menu,
                                definition.Key + ": (unsupported - " + typeLabel + ")",
                                false
                            );
                            if (unsupportedText != null)
                            {
                                unsupportedText.color = Color.gray;
                            }
                        }
                    }
                }
            }

            // Setup loopable navigation after a frame delay to ensure layout is complete
            if (Instance != null)
            {
                Instance.StartCoroutine(SetupNavigationDelayed(menu));
            }
        }

        static IEnumerator SetupNavigationDelayed(MenuContainer menu)
        {
            // Wait for layout and animation setup to complete
            yield return null;
            yield return null;

            SetupLoopableNavigation(menu);
        }

        static void SetupLoopableNavigation(MenuContainer menu)
        {
            if (menu == null)
            {
                LogError("SetupLoopableNavigation: menu is null");
                return;
            }

            // Collect only actual interactive buttons and toggles (skip text, spacers, disabled elements)
            List<Selectable> buttons = new List<Selectable>();
            foreach (Transform child in menu.transform)
            {
                // Skip spacers
                if (child.name == "Spacer")
                {
                    continue;
                }

                // Only get Button or Toggle components (not generic Selectable)
                Button btn = child.GetComponent<Button>();
                Toggle toggle = child.GetComponent<Toggle>();
                Slider slider = child.GetComponent<Slider>();

                Selectable selectable = null;
                if (btn != null && btn.enabled && btn.interactable)
                {
                    selectable = btn;
                }
                else if (toggle != null && toggle.enabled && toggle.interactable)
                {
                    selectable = toggle;
                }
                else if (slider != null && slider.enabled && slider.interactable)
                {
                    selectable = slider;
                }

                if (selectable != null)
                {
                    buttons.Add(selectable);
                    LogInfo("Added to navigation: " + child.name + " (Type: " + selectable.GetType().Name + ")");
                }
            }

            if (buttons.Count < 2)
            {
                LogInfo("Not enough buttons for loop navigation: " + buttons.Count);
                return;
            }

            // Set up wrap-around navigation
            for (int i = 0; i < buttons.Count; i++)
            {
                Navigation nav = buttons[i].navigation;
                nav.mode = Navigation.Mode.Explicit;

                // Up wraps to previous button (or last if at first)
                nav.selectOnUp = (i == 0) ? buttons[buttons.Count - 1] : buttons[i - 1];

                // Down wraps to next button (or first if at last)
                nav.selectOnDown = (i == buttons.Count - 1) ? buttons[0] : buttons[i + 1];

                buttons[i].navigation = nav;
            }

            LogInfo("Setup loopable navigation for " + buttons.Count + " buttons in menu: " + menu.name);
        }

        static void UpdateSliderValueText(MenuContainer menu, string sliderName, float value)
        {
            if (menu == null || string.IsNullOrEmpty(sliderName))
            {
                return;
            }

            // Find the slider by looking through menu children
            foreach (Transform child in menu.transform)
            {
                Text childText = child.GetComponentInChildren<Text>();
                if (childText != null && childText.text.StartsWith(sliderName))
                {
                    // Update text to show name and value
                    childText.text = sliderName + ": " + value.ToString("0.##");
                    return;
                }
            }
        }

        static void UpdateSliderValueTextInt(MenuContainer menu, string sliderName, int value)
        {
            if (menu == null || string.IsNullOrEmpty(sliderName))
            {
                return;
            }

            // Find the slider by looking through menu children
            foreach (Transform child in menu.transform)
            {
                Text childText = child.GetComponentInChildren<Text>();
                if (childText != null && childText.text.StartsWith(sliderName))
                {
                    // Update text to show name and value (no decimals)
                    childText.text = sliderName + ": " + value.ToString();
                    return;
                }
            }
        }

        // Helper method to find button by key name
        private static Button FindButtonByKeyName(MenuContainer menu, string keyName)
        {
            if (menu == null || string.IsNullOrEmpty(keyName))
                return null;

            foreach (Transform child in menu.transform)
            {
                Button btn = child.GetComponent<Button>();
                if (btn != null)
                {
                    Text btnText = btn.GetComponentInChildren<Text>();
                    if (btnText != null && btnText.text.Contains(keyName + ":"))
                    {
                        return btn;
                    }
                }
            }
            return null;
        }

        // Helper method to copy RectTransform properties
        private static void CopyRectTransformProperties(RectTransform source, RectTransform target)
        {
            if (source == null || target == null) return;

            target.anchoredPosition = source.anchoredPosition;
            target.sizeDelta = source.sizeDelta;
            target.anchorMin = source.anchorMin;
            target.anchorMax = source.anchorMax;
            target.pivot = source.pivot;
            target.localScale = source.localScale;
        }

        // Logging helpers
        public static void LogInfo(string message)
        {
            if (enableLogging != null && enableLogging.Value && Log != null)
            {
                // Add cyan color tag for console visibility
                Log.LogInfo("[LOGGING] " + message);
            }
        }

        public static void LogError(string message)
        {
            // Always log errors regardless of config
            if (Log != null)
            {
                Log.LogError(message);
            }
        }
    }

    // Harmony patch to prevent Menu_MainMenu.UpdateInput from crashing when EventSystem is disabled
    [HarmonyPatch(typeof(Menu_MainMenu), "UpdateInput")]
    class Patch_Menu_MainMenu_UpdateInput
    {
        static bool Prefix()
        {
            try
            {
                // Skip UpdateInput if EventSystem is disabled (during key capture)
                EventSystem eventSystem = EventSystem.current;
                if (eventSystem == null || !eventSystem.enabled)
                {
                    return false; // Skip original method
                }
                return true; // Run original method
            }
            catch (Exception e)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_Menu_MainMenu_UpdateInput: " + e.Message);
                }
                return true;
            }
        }
    }


    // Harmony patch to prevent EventSystemListener from crashing when EventSystem is disabled
    [HarmonyPatch(typeof(Necro.EventSystemListener), "Update")]
    class Patch_EventSystemListener_Update
    {
        static bool Prefix()
        {
            try
            {
                // Skip Update if EventSystem is disabled
                // This prevents NullReferenceException spam during key rebind capture
                EventSystem eventSystem = EventSystem.current;
                if (eventSystem == null || !eventSystem.enabled)
                {
                    return false; // Skip original method
                }
                return true; // Run original method
            }
            catch (Exception e)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_EventSystemListener_Update: " + e.Message);
                }
                return true;
            }
        }
    }

    // Harmony patch to fix ESC navigation when MenuContainer is open
    [HarmonyPatch(typeof(CharacterSelectorCamera), "UpdateMainMenu")]
    class Patch_CharacterSelector_MenuStack
    {
        static bool Prefix()
        {
            try
            {
                // Don't run UpdateMainMenu if menu stack is active
                // This prevents ESC from going to title screen when menus are open
                if (Menu_MainMenu.Instance != null && Menu_MainMenu.Instance.HasActiveStack)
                {
                    return false; // Skip original method
                }
                return true; // Run original method
            }
            catch (Exception e)
            {
                if (Plugin.Log != null && Plugin.enableLogging != null && Plugin.enableLogging.Value)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_CharacterSelector_MenuStack: " + e.Message);
                }
                return true;
            }
        }
    }

    // Harmony patch to close mod menus when friend list is about to open
    [HarmonyPatch(typeof(Necro.UI.FriendsMenuData), "ShowFriendsMenu")]
    class Patch_FriendsMenuData_ShowFriendsMenu
    {
        static void Prefix()
        {
            try
            {
                // Close all mod menus before game opens friend list
                Plugin.CloseAllModMenus();
            }
            catch (Exception e)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_FriendsMenuData_ShowFriendsMenu: " + e.Message);
                }
            }
        }
    }

    // Harmony patch to close mod menus when invite modal is about to appear
    [HarmonyPatch(typeof(Necro.UI.FriendsMenuData), "OnInvited")]
    class Patch_FriendsMenuData_OnInvited
    {
        static void Prefix()
        {
            try
            {
                // Close all mod menus before invite modal appears
                Plugin.CloseAllModMenus();
            }
            catch (Exception e)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_FriendsMenuData_OnInvited: " + e.Message);
                }
            }
        }
    }

    // Harmony patch to add Mod Manager button to in-game menu
    [HarmonyPatch(typeof(Menu_MainMenu), "PopulateInGameMenu")]
    class Patch_PopulateInGameMenu
    {
        static void Postfix(Menu_MainMenu __instance, MenuContainer m)
        {
            try
            {
                if (__instance == null || m == null)
                {
                    return;
                }

                // Add Mod Manager button - it will appear at bottom naturally
                Button modButton = __instance.AddButtonMenuItem(m, "Mods",
                    new UnityAction(Plugin.ShowModList), null, null);

                if (modButton != null)
                {
                    modButton.name = "ModManager";

                    // Position before Options (or at a reasonable spot if Options not found)
                    Transform optionsBtn = null;
                    foreach (Transform child in m.transform)
                    {
                        Text btnText = child.GetComponentInChildren<Text>();
                        if (btnText != null && btnText.text.Contains("OPTIONS"))
                        {
                            optionsBtn = child;
                            break;
                        }
                    }

                    if (optionsBtn != null)
                    {
                        int optionsIndex = optionsBtn.GetSiblingIndex();
                        modButton.transform.SetSiblingIndex(optionsIndex);
                    }
                    else
                    {
                        // Fallback: move to second position
                        modButton.transform.SetSiblingIndex(1);
                    }

                    if (Plugin.enableLogging != null && Plugin.enableLogging.Value && Plugin.Log != null)
                    {
                        Plugin.Log.LogInfo("[ModConfigMenu] In-game Mod Config Menu button added");
                    }
                }
            }
            catch (Exception e)
            {
                if (Plugin.Log != null && Plugin.enableLogging != null && Plugin.enableLogging.Value)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_PopulateInGameMenu: " + e.Message);
                }
            }
        }
    }

    // Harmony patch to close modals when menu closes (e.g. pressing Start button)
    [HarmonyPatch(typeof(Necro.UI.AnimatedScreenController), "CloseCurrent")]
    class Patch_AnimatedScreenController_CloseCurrent
    {
        static void Prefix(Necro.UI.AnimatedScreenController __instance)
        {
            try
            {
                // When a menu is closing, check if it's one of our mod menus
                if (__instance != null && __instance.Peek() != null)
                {
                    var currentScreen = __instance.Peek();
                    if (currentScreen != null && currentScreen.animator != null)
                    {
                        string screenName = currentScreen.animator.name;

                        // If it's one of our mod menus closing, destroy any active modals
                        if (screenName != null && screenName.Contains("MOD_"))
                        {
                            GameObject modalObj = GameObject.Find("Bootstrapper/Main Canvas/Modal Dialog Controller");
                            if (modalObj != null && modalObj.activeInHierarchy)
                            {
                                // Close the modal by deactivating it
                                modalObj.SetActive(false);
                                Plugin.LogInfo("Closed modal because mod menu is closing");
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("[ModConfigMenu] Error in Patch_AnimatedScreenController_CloseCurrent: " + e.Message);
                }
            }
        }
    }
}
