#nullable enable
#pragma warning disable CS8602
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using AmongUs.GameOptions;

namespace AmongUsPCMod
{
    internal static class FACLobbySettingsUI
    {
        private const int MaskLayer = 20;
        private const int TabIdFacSettings = 3; // 4th tab (0=Presets, 1=Game, 2=Roles, 3=FAC)

        private static GameOptionsMenu? _facSettingsTab;
        private static PassiveButton? _facSettingsBtn;
                private static MethodInfo? _getComponentsMethod;
        private static MethodInfo? _il2CppTypeOfMethod;
         private static MethodInfo? _tryCastMethod;

        internal static T[] GetAllComponents<T>(GameObject go, bool includeInactive = true) where T : Component
        {
            if (go == null) return Array.Empty<T>();

            if (_getComponentsMethod == null)
            {
                _getComponentsMethod = typeof(GameObject).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "GetComponentsInChildren"
                                      && !m.IsGenericMethod
                                      && m.GetParameters().Length == 2
                                      && m.GetParameters()[1].ParameterType == typeof(bool));
            }

            if (_getComponentsMethod == null) return Array.Empty<T>();

            object typeArg = typeof(T);
            Type paramType = _getComponentsMethod.GetParameters()[0].ParameterType;
            if (paramType != typeof(Type))
            {
                if (_il2CppTypeOfMethod == null)
                {
                    var il2cppTypeClass = typeof(Il2CppInterop.Runtime.Il2CppType);
                    _il2CppTypeOfMethod = il2cppTypeClass.GetMethod("Of", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                }
                if (_il2CppTypeOfMethod != null)
                {
                    typeArg = _il2CppTypeOfMethod.MakeGenericMethod(typeof(T)).Invoke(null, null)!;
                }
            }

            var rawObj = _getComponentsMethod.Invoke(go, new object[] { typeArg, includeInactive });
            if (rawObj is System.Collections.IEnumerable enumerable)
            {
                var list = new List<T>();
                foreach (var item in enumerable)
                {
                    if (item is T cast)
                    {
                        list.Add(cast);
                    }
                          else if (item != null)
                    {
                        if (_tryCastMethod == null)
                        {
                            _tryCastMethod = item.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                                .FirstOrDefault(m => m.Name == "TryCast" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
                        }
                        if (_tryCastMethod != null)
                        {
                            var casted = _tryCastMethod.MakeGenericMethod(typeof(T)).Invoke(item, null) as T;
                            if (casted != null) list.Add(casted);
                        }
                    }

                }
                return list.ToArray();
            }

            return Array.Empty<T>();
        }

        internal static T? GetFirstComponent<T>(GameObject go, bool includeInactive = true) where T : Component
        {
            var all = GetAllComponents<T>(go, includeInactive);
            return all.Length > 0 ? all[0] : null;
        }
              
                private static MethodInfo? _convertDelegateMethod;

        private static UnityEngine.Events.UnityAction ToUnityAction(Action action)
        {
            if (_convertDelegateMethod == null)
            {
                var rawMethod = typeof(DelegateSupport).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "ConvertDelegate"
                                      && m.IsGenericMethodDefinition
                                      && m.GetParameters().Length == 1);
                if (rawMethod != null)
                {
                    _convertDelegateMethod = rawMethod.MakeGenericMethod(typeof(UnityEngine.Events.UnityAction));
                }
            }

            if (_convertDelegateMethod != null)
            {
                return (UnityEngine.Events.UnityAction)_convertDelegateMethod.Invoke(null, new object[] { action })!;
            }

            return (UnityEngine.Events.UnityAction)(object)action;
        }

        // Balanced Mid-Tone Violet & Slate Palette
        private static readonly Color TabViolet = new Color(0.43f, 0.21f, 0.85f, 1f);          // #6E35D9
        private static readonly Color HeaderIndigo = new Color(0.24f, 0.17f, 0.37f, 1f);       // #3D2C5E
        private static readonly Color HeaderTextLavender = new Color(0.69f, 0.61f, 0.85f, 1f); // #B19CD9
        private static readonly Color RowCharcoal = new Color(0.16f, 0.18f, 0.24f, 0.95f);     // #2A2D3D
        private static readonly Color ValueCyan = new Color(0.37f, 0.92f, 0.83f, 1f);          // #5EEAD4

        private static readonly Dictionary<string, string> KeyToStaticFieldMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "InstaBanPopularCheats", nameof(ExpertManagerPlugin.InstaBanPopularCheats) },
            { "ProtocolFrog", nameof(ExpertManagerPlugin.configProtocolFrog) },
            { "ProtocolFrogBan", nameof(ExpertManagerPlugin.configProtocolFrogBan) },
            { "MiniGameMaxSeconds", nameof(ExpertManagerPlugin.configFrogMaxSeconds) },
            { "MiniGameCooldownSeconds", nameof(ExpertManagerPlugin.configFrogCooldownSeconds) },
            { "MiniGameCooldownBan", nameof(ExpertManagerPlugin.configFrogCooldownBan) },
            { "TrackAdminTable", nameof(ExpertManagerPlugin.configFrogTrackAdmin) },
            { "TrackVitals", nameof(ExpertManagerPlugin.configFrogTrackVitals) },
            { "TrackMiraDoorLog", nameof(ExpertManagerPlugin.configFrogTrackDoorLog) },
            { "TrackFungleBinoculars", nameof(ExpertManagerPlugin.configFrogTrackBinoculars) },
            { "TintLobbyEngines", nameof(ExpertManagerPlugin.configLobbyEngineTint) },
            { "LobbyEngineColor", nameof(ExpertManagerPlugin.configLobbyEngineColor) },
            { "MapDeviceIcons", nameof(ExpertManagerPlugin.configMapIcons) },
            { "MapDeviceIconScale", nameof(ExpertManagerPlugin.configMapIconScale) },
            { "EnableAntiHostSpoofing", nameof(ExpertManagerPlugin.configEnableAntiHostSpoof) },
            { "EnableRpcInterceptor", nameof(ExpertManagerPlugin.configEnableRpcInterceptor) },
            { "HostGuardProtocolPrivacy", nameof(ExpertManagerPlugin.configEnableProtocolPrivacy) },
            };

        private static readonly Dictionary<string, string[]> KnownStringChoices = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "LightweightQuality", new[] { "Auto", "On", "Off" } },
            { "IncomingLanguage", new[] { "Auto", "English", "Spanish", "SpanishLATAM", "French", "German", "Italian", "Portuguese", "Russian", "Japanese", "Korean", "ChineseSimplified", "ChineseTraditional", "Dutch", "Irish", "Bisaya" } },
            { "OutgoingLanguage", new[] { "English", "Spanish", "SpanishLATAM", "French", "German", "Italian", "Portuguese", "Russian", "Japanese", "Korean", "ChineseSimplified", "ChineseTraditional", "Dutch", "Irish", "Bisaya" } },
            { "EnableCustomRoleShuffle", new[] { "Off", "On" } },
	    { "RngAlgorithm", new[] { "Crypto", "Pcg32", "Xoshiro256", "MersenneTwister", "Xorshift", "DotNetRandom" } },
	    { "ShuffleAlgorithm", new[] { "FisherYates", "InsideOutFisherYates", "RiffleCutAndShuffle", "MultiPassFisherYates" } },
            { "TranslationProvider", new[] { "Google", "MyMemory", "Lingva", "OfflineXML" } },
            { "MeetingPunishment", new[] { "Kick", "Ban", "None" } },
            { "SeekSabotage", new[] { "Doors", "Comms" } },
            { "InMatchStatusPosition", new[] { "Bottom", "Top", "TopRight" } },
            { "AprilFoolsMode", new[] { "Disabled", "Horse", "Seeker", "Long", "LongHorse", "Classic" } },
            { "AdminCommandPrefix", new[] { "/", "!", ".", "?", "#" } },
        };
     private static bool _lazyConfigsBound;
        private static void ForceBindAllLazyConfigs(ConfigFile primaryConfig)
        {
          if (_lazyConfigsBound) return;
         _lazyConfigsBound = true;
            try
            {
                var asm = typeof(ExpertManagerPlugin).Assembly;
                foreach (var type in asm.GetTypes())
                {
                    if (type == typeof(ExpertManagerPlugin) || type == typeof(FACLobbySettingsUI)) continue;

                    var ensureMethod = type.GetMethod("Ensure", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
                    if (ensureMethod != null)
                    {
                        try { ensureMethod.Invoke(null, null); } catch { }
                        continue;
                    }

                    var initMethod = type.GetMethod("InitConfig", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(ConfigFile) }, null);
                    if (initMethod != null)
                    {
                        try { initMethod.Invoke(null, new object[] { primaryConfig }); } catch { }
                    }
                }
            }
            catch { }
        }

        private static IEnumerable<(string sectionTitle, ConfigEntryBase entry)> CollectAllModConfigs(ConfigFile primaryConfig)
        {
            ForceBindAllLazyConfigs(primaryConfig);

            foreach (var def in primaryConfig.Keys)
            {
                var entry = primaryConfig[def];
                if (entry == null) continue;
                yield return (entry.Definition.Section, entry);
            }

            ConfigFile? p2Config = FindP2ConfigFile();
            if (p2Config != null && !ReferenceEquals(p2Config, primaryConfig))
            {
                foreach (var def in p2Config.Keys)
                {
                    var entry = p2Config[def];
                    if (entry == null) continue;
                    yield return ($"[P2] {entry.Definition.Section}", entry);
                }
            }
        }

        private static ConfigFile? FindP2ConfigFile()
        {
            try
            {
                var p2Type = typeof(ExpertManagerPlugin).Assembly.GetType("AmongUsPCMod.FACConfigsP2");
                if (p2Type == null) return null;

                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                foreach (var field in p2Type.GetFields(flags))
                {
                    if (typeof(ConfigFile).IsAssignableFrom(field.FieldType))
                        return field.GetValue(null) as ConfigFile;
                }
                foreach (var prop in p2Type.GetProperties(flags))
                {
                    if (typeof(ConfigFile).IsAssignableFrom(prop.PropertyType))
                        return prop.GetValue(null) as ConfigFile;
                }
            }
            catch { }
            return null;
        }

        private static void SyncStaticFieldFromConfig(ConfigEntryBase entry)
        {
            try
            {
                string key = entry.Definition.Key;
                string fieldName = KeyToStaticFieldMap.TryGetValue(key, out var mapped) ? mapped : key;

                var field = typeof(ExpertManagerPlugin).GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (field != null && entry.BoxedValue != null)
                {
                    object converted = Convert.ChangeType(entry.BoxedValue, field.FieldType);
                    field.SetValue(null, converted);

                    if (key.Equals("InstaBanPopularCheats", StringComparison.OrdinalIgnoreCase))
                        ExpertManagerPlugin.configStrictInstaBan = Convert.ToBoolean(entry.BoxedValue);
                    else if (key.Equals("EnableRpcInterceptor", StringComparison.OrdinalIgnoreCase))
                        ExpertManagerPlugin.configApplyRpcInterceptor = Convert.ToBoolean(entry.BoxedValue);
                }

                if (key.Equals("UnlockFPS", StringComparison.OrdinalIgnoreCase) && entry.BoxedValue is bool unlock)
                {
                    Application.targetFrameRate = unlock ? 120 : 60;
                }
            }
            catch { }
        }
             private static bool _tabPopulated;
                internal static void BuildTabs(GameSettingMenu menu)
        {
          
            if (menu == null || ExpertManagerPlugin.Instance == null) return;
          
           using (FACPerformanceCore.Scope("LobbySettingsUI.BuildTabs"))
          {
            var config = ExpertManagerPlugin.Instance.Config;

            _tabPopulated = false;
            if (_facSettingsTab != null) UnityEngine.Object.Destroy(_facSettingsTab.gameObject);
            if (_facSettingsBtn != null) UnityEngine.Object.Destroy(_facSettingsBtn.gameObject);

            float stepY = -0.64f;
            if (menu.GameSettingsButton != null && menu.RoleSettingsButton != null)
            {
                stepY = menu.RoleSettingsButton.transform.localPosition.y - menu.GameSettingsButton.transform.localPosition.y;
            }

            // (Removed PanelSprite resizing so tabs are no longer cut off or darkened)

            (_facSettingsBtn, _facSettingsTab) = CreateCustomTab(
                menu,
                TabIdFacSettings,
                "FAC Settings",
                "Configuration for the Final Anti-Cheat mod. Both config files.",
                TabViolet,
                yOffset: stepY * 2f
            );
/*
            if (_facSettingsTab != null)
            {
                PopulateSettingsTab(menu, _facSettingsTab, config);
            }
         */
     }
}

               private static (PassiveButton? btn, GameOptionsMenu? tab) CreateCustomTab(
            GameSettingMenu menu,
            int tabId,
            string title,
            string description,
            Color themeColor,
            float yOffset)
        {
            if (menu.GameSettingsButton == null || menu.GameSettingsTab == null)
                return (null, null);

            var btn = UnityEngine.Object.Instantiate(menu.GameSettingsButton, menu.GameSettingsButton.transform.parent);
            btn.name = title;
            btn.gameObject.SetActive(true);
            btn.transform.localPosition = menu.GameSettingsButton.transform.localPosition + new Vector3(0f, yOffset, 0f);

           foreach (var translator in GetAllComponents<TextTranslatorTMP>(btn.gameObject, true))
          {
    UnityEngine.Object.Destroy(translator);
          }

       var tmp = GetFirstComponent<TextMeshPro>(btn.gameObject, true);
              if (tmp != null) tmp.SetText(title);


            var dark = themeColor * 0.55f;
            dark.a = 1f;
            if (btn.activeSprites != null)
            {
                var sr = GetFirstComponent<SpriteRenderer>(btn.activeSprites, true);
                if (sr != null) sr.color = themeColor * 0.85f;
            }
            if (btn.inactiveSprites != null)
            {
                var sr = GetFirstComponent<SpriteRenderer>(btn.inactiveSprites, true);
                if (sr != null) sr.color = dark;
            }
            if (btn.selectedSprites != null)
            {
                var sr = GetFirstComponent<SpriteRenderer>(btn.selectedSprites, true);
                if (sr != null) sr.color = themeColor;
            }


            btn.activeTextColor = Color.white;
            btn.inactiveTextColor = new Color(0.85f, 0.80f, 0.95f, 1f);
            btn.selectedTextColor = Color.white;

            btn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            btn.OnMouseOver = new UnityEngine.Events.UnityEvent();
            btn.OnClick.AddListener(ToUnityAction(() =>
            {
                menu.ChangeTab(tabId, false);
                if (menu.MenuDescriptionText != null)
                {
                    menu.MenuDescriptionText.text = description;
                }
            }));

            var tab = UnityEngine.Object.Instantiate(menu.GameSettingsTab, menu.GameSettingsTab.transform.parent);
            tab.name = title + "_Tab";
            tab.enabled = false;
            tab.gameObject.SetActive(false);

            if (tab.scrollBar != null && tab.scrollBar.Inner != null)
            {
                var inner = tab.scrollBar.Inner;
                for (int i = inner.childCount - 1; i >= 0; i--)
                {
                    UnityEngine.Object.Destroy(inner.GetChild(i).gameObject);
                }
            }

            return (btn, tab);
        }

        private static int GetSectionSortOrder(string sectionName)
        {
            if (sectionName.StartsWith("[P2]", StringComparison.OrdinalIgnoreCase)) return 500;
            var match = Regex.Match(sectionName, @"^(\d+)\.");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int num))
            {
                return num;
            }
            return 200;
        }

        private static void PopulateSettingsTab(GameSettingMenu menu, GameOptionsMenu tab, ConfigFile primaryConfig)
        {
                    float cursorY = 0.35f; // Top margin so first header isn't clipped
            var groupedSections = CollectAllModConfigs(primaryConfig)
                .GroupBy(item => item.sectionTitle)
                .OrderBy(g => GetSectionSortOrder(g.Key))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
               
             // Live GameMode Switcher 
            if (GameState.IsHost && GameState.IsLobby)
            {
                cursorY += 0.20f;
                SpawnHeader(tab, "0. Lobby Game Mode", cursorY);
                cursorY += 0.72f;
                if (SpawnGameModeSwitcherRow(menu, tab, cursorY))
                {
                    cursorY += 0.48f;
                }
            }
                 

            foreach (var section in groupedSections)
            {
                cursorY += 0.20f;
                SpawnHeader(tab, section.Key, cursorY);
                cursorY += 0.72f;

                foreach (var item in section)
                {
                    if (SpawnOptionRow(menu, tab, item.entry, cursorY))
                    {
                        cursorY += 0.48f;
                    }
                }
            }

            if (tab.scrollBar != null)
            {
                tab.scrollBar.SetYBoundsMax(Mathf.Max(0f, cursorY - 1.75f)); // Extra bottom scroll room
                tab.scrollBar.ScrollRelative(Vector2.zero);
            }
        }
        private static void SpawnHeader(GameOptionsMenu tab, string headerTitle, float cursorY)
        {
            if (tab.categoryHeaderOrigin == null || tab.settingsContainer == null) return;

            var header = UnityEngine.Object.Instantiate(tab.categoryHeaderOrigin, tab.settingsContainer);
            header.transform.localScale = Vector3.one * 0.63f;
            header.transform.localPosition = new Vector3(-0.903f, 2f - cursorY, -2f);

            foreach (var translator in GetAllComponents<TextTranslatorTMP>(header.gameObject, true))
          {
               UnityEngine.Object.Destroy(translator);
          }


            if (header.Title != null)
            {
                header.Title.text = headerTitle;
                header.Title.color = HeaderTextLavender;
                header.Title.outlineColor = Color.black;
                header.Title.outlineWidth = 0.2f;
                header.Title.fontSizeMax = 5f;
                if (header.Title.fontMaterial != null)
                {
                    header.Title.fontMaterial.SetFloat("_StencilComp", 3f);
                    header.Title.fontMaterial.SetFloat("_Stencil", MaskLayer);
                }
            }

            if (header.Background != null)
            {
                header.Background.color = HeaderIndigo;
                if (header.Background.material != null)
                    header.Background.material.SetInt(PlayerMaterial.MaskLayer, MaskLayer);
            }
            if (header.Divider != null)
            {
                header.Divider.color = TabViolet;
                if (header.Divider.material != null)
                    header.Divider.material.SetInt(PlayerMaterial.MaskLayer, MaskLayer);
            }
        }

        private static bool SpawnOptionRow(GameSettingMenu menu, GameOptionsMenu tab, ConfigEntryBase entry, float cursorY)
        {
            string label = FormatFriendlyName(entry.Definition.Key);
            string desc = entry.Description?.Description ?? label;
            Type settingType = entry.SettingType;

            // 1) BOOLEAN -> ToggleOption Checkbox
            if (settingType == typeof(bool) && entry is ConfigEntry<bool> boolEntry && tab.checkboxOrigin != null)
            {
                var toggle = UnityEngine.Object.Instantiate(tab.checkboxOrigin, tab.settingsContainer);
                toggle.enabled = false;
                toggle.transform.localPosition = new Vector3(1.4f, 2f - cursorY, 0f);
                ApplyMaskAndLabelStyle(tab, toggle, toggle.TitleText, label);

                if (toggle.CheckMark != null)
                {
                    toggle.CheckMark.enabled = boolEntry.Value;
                    toggle.CheckMark.color = ValueCyan;
                }

                if (toggle.buttons != null && toggle.buttons.Count > 0)
                {
                    var btn = toggle.buttons[0];
                    btn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    btn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        boolEntry.Value = !boolEntry.Value;
                        if (toggle.CheckMark != null) toggle.CheckMark.enabled = boolEntry.Value;
                        SyncStaticFieldFromConfig(entry);
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                return true;
            }

            // 2) INT -> NumberOption (+/-)
            if (settingType == typeof(int) && entry is ConfigEntry<int> intEntry && tab.numberOptionOrigin != null)
            {
                int min = -1, max = 1000, step = 1;
                if (entry.Description?.AcceptableValues is AcceptableValueRange<int> range)
                {
                    min = range.MinValue;
                    max = range.MaxValue;
                }
                else
                {
                    if (intEntry.Value >= 0) min = 0;
                    if (intEntry.Value > 100 || entry.Definition.Key.Contains("Fps", StringComparison.OrdinalIgnoreCase))
                    {
                        max = 1000;
                        step = 10;
                    }
                }

                var numOpt = UnityEngine.Object.Instantiate(tab.numberOptionOrigin, tab.settingsContainer);
                numOpt.enabled = false;
                numOpt.transform.localPosition = new Vector3(1.4f, 2f - cursorY, 0f);
                ApplyMaskAndLabelStyle(tab, numOpt, numOpt.TitleText, label);
                if (numOpt.ValueText != null) numOpt.ValueText.color = ValueCyan;

                void RefreshInt()
                {
                    if (numOpt.ValueText != null) numOpt.ValueText.text = intEntry.Value.ToString();
                    if (numOpt.PlusBtn != null) numOpt.PlusBtn.SetInteractable(intEntry.Value < max);
                    if (numOpt.MinusBtn != null) numOpt.MinusBtn.SetInteractable(intEntry.Value > min);
                }
                RefreshInt();

                if (numOpt.PlusBtn != null)
                {
                    numOpt.PlusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    numOpt.PlusBtn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        intEntry.Value = Math.Clamp(intEntry.Value + step, min, max);
                       SyncStaticFieldFromConfig(entry);
                        RefreshInt();
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                if (numOpt.MinusBtn != null)
                {
                    numOpt.MinusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    numOpt.MinusBtn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        intEntry.Value = Math.Clamp(intEntry.Value - step, min, max);
                        SyncStaticFieldFromConfig(entry);
                        RefreshInt();
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                return true;
            }

            // 3) FLOAT -> NumberOption (+/-)
            if (settingType == typeof(float) && entry is ConfigEntry<float> floatEntry && tab.numberOptionOrigin != null)
            {
                float min = -10f, max = 120f, step = 0.5f;
                if (entry.Description?.AcceptableValues is AcceptableValueRange<float> range)
                {
                    min = range.MinValue;
                    max = range.MaxValue;
                }
                else
                {
                    if (floatEntry.Value >= 0f) min = 0f;
                    if (floatEntry.Value <= 2f && min >= 0f) step = 0.05f;
                }

                var numOpt = UnityEngine.Object.Instantiate(tab.numberOptionOrigin, tab.settingsContainer);
                numOpt.enabled = false;
                numOpt.transform.localPosition = new Vector3(1.4f, 2f - cursorY, 0f);
                ApplyMaskAndLabelStyle(tab, numOpt, numOpt.TitleText, label);
                if (numOpt.ValueText != null) numOpt.ValueText.color = ValueCyan;

                void RefreshFloat()
                {
                    if (numOpt.ValueText != null) numOpt.ValueText.text = floatEntry.Value.ToString("0.##");
                    if (numOpt.PlusBtn != null) numOpt.PlusBtn.SetInteractable(floatEntry.Value < max);
                    if (numOpt.MinusBtn != null) numOpt.MinusBtn.SetInteractable(floatEntry.Value > min);
                }
                RefreshFloat();

                if (numOpt.PlusBtn != null)
                {
                    numOpt.PlusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    numOpt.PlusBtn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        floatEntry.Value = (float)Math.Round(Math.Clamp(floatEntry.Value + step, min, max), 2);
                        SyncStaticFieldFromConfig(entry);
                        RefreshFloat();
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                if (numOpt.MinusBtn != null)
                {
                    numOpt.MinusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    numOpt.MinusBtn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        floatEntry.Value = (float)Math.Round(Math.Clamp(floatEntry.Value - step, min, max), 2);
                        SyncStaticFieldFromConfig(entry);
                        RefreshFloat();
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                return true;
            }

            // 4) ENUM -> NumberOption cycler
            if (settingType.IsEnum && tab.numberOptionOrigin != null)
            {
                Array values = Enum.GetValues(settingType);
                if (values.Length == 0) return false;

                var numOpt = UnityEngine.Object.Instantiate(tab.numberOptionOrigin, tab.settingsContainer);
                numOpt.enabled = false;
                numOpt.transform.localPosition = new Vector3(1.4f, 2f - cursorY, 0f);
                ApplyMaskAndLabelStyle(tab, numOpt, numOpt.TitleText, label);
                if (numOpt.ValueText != null) numOpt.ValueText.color = ValueCyan;

                void RefreshEnum()
                {
                    if (numOpt.ValueText != null) numOpt.ValueText.text = entry.BoxedValue?.ToString() ?? "";
                    if (numOpt.PlusBtn != null) numOpt.PlusBtn.SetInteractable(true);
                    if (numOpt.MinusBtn != null) numOpt.MinusBtn.SetInteractable(true);
                }
                RefreshEnum();

                if (numOpt.PlusBtn != null)
                {
                    numOpt.PlusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    numOpt.PlusBtn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        int idx = Array.IndexOf(values, entry.BoxedValue);
                        entry.BoxedValue = values.GetValue((idx + 1) % values.Length);
                        SyncStaticFieldFromConfig(entry);
                        RefreshEnum();
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                if (numOpt.MinusBtn != null)
                {
                    numOpt.MinusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    numOpt.MinusBtn.OnClick.AddListener(ToUnityAction(() =>
                    {
                        int idx = Array.IndexOf(values, entry.BoxedValue);
                        entry.BoxedValue = values.GetValue((idx - 1 + values.Length) % values.Length);
                        SyncStaticFieldFromConfig(entry);
                        RefreshEnum();
                        if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                    }));
                }
                return true;
            }

            // 5) STRING -> Cycler or plain-text display
            if (settingType == typeof(string) && entry is ConfigEntry<string> strEntry && tab.numberOptionOrigin != null)
            {
                var numOpt = UnityEngine.Object.Instantiate(tab.numberOptionOrigin, tab.settingsContainer);
                numOpt.enabled = false;
                numOpt.transform.localPosition = new Vector3(1.4f, 2f - cursorY, 0f);
                ApplyMaskAndLabelStyle(tab, numOpt, numOpt.TitleText, label);
                if (numOpt.ValueText != null) numOpt.ValueText.color = ValueCyan;

                string[]? choices = null;
                if (entry.Description?.AcceptableValues is AcceptableValueList<string> list && list.AcceptableValues.Length > 0)
                    choices = list.AcceptableValues;
                else if (KnownStringChoices.TryGetValue(entry.Definition.Key, out var known))
                    choices = known;

                if (choices != null && choices.Length > 0)
                {
                    void RefreshChoices()
                    {
                        if (numOpt.ValueText != null) numOpt.ValueText.text = strEntry.Value ?? choices[0];
                        if (numOpt.PlusBtn != null) numOpt.PlusBtn.SetInteractable(true);
                        if (numOpt.MinusBtn != null) numOpt.MinusBtn.SetInteractable(true);
                    }
                    RefreshChoices();

                    if (numOpt.PlusBtn != null)
                    {
                        numOpt.PlusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                        numOpt.PlusBtn.OnClick.AddListener(ToUnityAction(() =>
                        {
                            int idx = Array.FindIndex(choices, c => string.Equals(c, strEntry.Value, StringComparison.OrdinalIgnoreCase));
                            strEntry.Value = choices[(idx + 1 + choices.Length) % choices.Length];
                                                       SyncStaticFieldFromConfig(entry);
                            RefreshChoices();
                            if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                        }));
                    }
                    if (numOpt.MinusBtn != null)
                    {
                        numOpt.MinusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                        numOpt.MinusBtn.OnClick.AddListener(ToUnityAction(() =>
                        {
                            int idx = Array.FindIndex(choices, c => string.Equals(c, strEntry.Value, StringComparison.OrdinalIgnoreCase));
                            strEntry.Value = choices[(idx - 1 + choices.Length) % choices.Length];
                            SyncStaticFieldFromConfig(entry);
                            RefreshChoices();
                            if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                        }));
                    }
                }
                                   else
                {
                    string plainVal = (strEntry.Value ?? "").RemoveHtmlTags();
                    if (numOpt.ValueText != null)
                        numOpt.ValueText.text = plainVal.Length > 14 ? plainVal.Substring(0, 14) + "..." : (plainVal.Length == 0 ? "(empty)" : plainVal);
                    if (numOpt.PlusBtn != null) numOpt.PlusBtn.SetInteractable(false);
                    if (numOpt.MinusBtn != null) numOpt.MinusBtn.SetInteractable(false);
                }
                return true;
            }                

            return false;  
        }
                private static bool SpawnGameModeSwitcherRow(GameSettingMenu menu, GameOptionsMenu tab, float cursorY)
        {
            if (tab.numberOptionOrigin == null || GameOptionsManager.Instance == null) return false;

            GameModes[] modes = new[]
            {
                GameModes.Normal,
                GameModes.HideNSeek,
                GameModes.NormalFools,
                GameModes.SeekFools
            };

            var numOpt = UnityEngine.Object.Instantiate(tab.numberOptionOrigin, tab.settingsContainer);
            numOpt.enabled = false;
            numOpt.transform.localPosition = new Vector3(1.4f, 2f - cursorY, 0f);
            ApplyMaskAndLabelStyle(tab, numOpt, numOpt.TitleText, "Game Mode");
            if (numOpt.ValueText != null) numOpt.ValueText.color = ValueCyan;

            void RefreshMode()
            {
                if (GameOptionsManager.Instance == null) return;
                if (numOpt.ValueText != null)
                    numOpt.ValueText.text = GameOptionsManager.Instance.currentGameMode.ToString();
                if (numOpt.PlusBtn != null) numOpt.PlusBtn.SetInteractable(true);
                if (numOpt.MinusBtn != null) numOpt.MinusBtn.SetInteractable(true);
            }
            RefreshMode();

            void ApplyMode(GameModes targetMode)
            {
                if (!GameState.IsHost || !GameState.IsLobby || GameOptionsManager.Instance == null) return;

                FACGameModeSwitchPatch.SavedGameMode = targetMode;
                GameOptionsManager.Instance.SwitchGameMode(targetMode);

                try
                {
                    if (GameManager.Instance != null && GameManager.Instance.LogicOptions != null)
                        GameManager.Instance.LogicOptions.SyncOptions();
                }
                catch { }

                RefreshMode();
                if (menu.MenuDescriptionText != null)
                    menu.MenuDescriptionText.text = $"Switches the active lobby game mode ({targetMode}) and preserves it after matches.";
            }

            if (numOpt.PlusBtn != null)
            {
                numOpt.PlusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                numOpt.PlusBtn.OnClick.AddListener(ToUnityAction(() =>
                {
                    var cur = GameOptionsManager.Instance.currentGameMode;
                    int idx = Array.IndexOf(modes, cur);
                    ApplyMode(modes[(idx + 1 + modes.Length) % modes.Length]);
                }));
            }

            if (numOpt.MinusBtn != null)
            {
                numOpt.MinusBtn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                numOpt.MinusBtn.OnClick.AddListener(ToUnityAction(() =>
                {
                    var cur = GameOptionsManager.Instance.currentGameMode;
                    int idx = Array.IndexOf(modes, cur);
                    ApplyMode(modes[(idx - 1 + modes.Length) % modes.Length]);
                }));
            }

            return true;
        }


        private static TextBoxTMP? _cachedTextBoxOrigin;

        private static bool TryAttachInlineTextBox(
            GameSettingMenu menu,
            GameOptionsMenu tab,
            NumberOption numOpt,
            ConfigEntry<string> strEntry,
            string desc)
        {
            if (_cachedTextBoxOrigin == null && HudManager.Instance != null && HudManager.Instance.Chat != null)
            {
                var freeChat = HudManager.Instance.Chat.freeChatField;
                if (freeChat != null && freeChat.textArea != null)
                {
                    _cachedTextBoxOrigin = freeChat.textArea;
                }
            }

            if (_cachedTextBoxOrigin == null) return false;

            // Hide +/- buttons and static value label on this row
            if (numOpt.PlusBtn != null) numOpt.PlusBtn.gameObject.SetActive(false);
            if (numOpt.MinusBtn != null) numOpt.MinusBtn.gameObject.SetActive(false);
            if (numOpt.ValueText != null) numOpt.ValueText.gameObject.SetActive(false);

            var tb = UnityEngine.Object.Instantiate(_cachedTextBoxOrigin, numOpt.transform);
            tb.name = "InlineStringInput_" + strEntry.Definition.Key;
            tb.transform.localPosition = new Vector3(0.45f, 0f, -1f);
            tb.transform.localScale = new Vector3(0.42f, 0.55f, 1f);
            tb.characterLimit = 64;
            tb.AllowSymbols = true;
            tb.AllowPaste = true;
            tb.AllowEmail = true;
            tb.ClearOnFocus = false;
            tb.SetText(strEntry.Value ?? "");

            // Apply scroll mask & theme colors to the TextBoxTMP visuals
            foreach (var sr in GetAllComponents<SpriteRenderer>(tb.gameObject, true))
            {
                sr.color = new Color(0.11f, 0.12f, 0.18f, 1f);
                if (sr.material != null) sr.material.SetInt(PlayerMaterial.MaskLayer, MaskLayer);
            }
            if (tb.outputText != null)
            {
                tb.outputText.color = ValueCyan;
                tb.outputText.alignment = TextAlignmentOptions.Center;
                if (tb.outputText.fontMaterial != null)
                {
                    tb.outputText.fontMaterial.SetFloat("_StencilComp", 3f);
                    tb.outputText.fontMaterial.SetFloat("_Stencil", MaskLayer);
                }
            }

            // Restrict click collider to the scroll view mask
            var col = GetFirstComponent<BoxCollider2D>(tb.gameObject, true);
            var passive = GetFirstComponent<PassiveButton>(tb.gameObject, true);
            if (passive != null && tab.ButtonClickMask != null)
            {
                passive.ClickMask = tab.ButtonClickMask;
            }
            if (passive != null)
            {
                passive.OnClick.AddListener(ToUnityAction(() =>
                {
                    if (menu.MenuDescriptionText != null) menu.MenuDescriptionText.text = desc;
                }));
            }
            tb.OnChange = new UnityEngine.UI.Button.ButtonClickedEvent();
            tb.OnChange.AddListener(ToUnityAction(() =>
            {
                strEntry.Value = tb.text ?? "";
                SyncStaticFieldFromConfig(strEntry);
            }));

            tb.OnEnter = new UnityEngine.UI.Button.ButtonClickedEvent();
            tb.OnEnter.AddListener(ToUnityAction(() =>
            {
                strEntry.Value = tb.text ?? "";
                SyncStaticFieldFromConfig(strEntry);
                tb.LoseFocus();
            }));

            return true;
        }


        private static void ApplyMaskAndLabelStyle(GameOptionsMenu tab, OptionBehaviour option, TextMeshPro titleTmp, string labelText)
        {
            if (tab.ButtonClickMask != null) option.SetClickMask(tab.ButtonClickMask);

            foreach (var translator in GetAllComponents<TextTranslatorTMP>(option.gameObject, true))
{
    UnityEngine.Object.Destroy(translator);
}
foreach (var sr in GetAllComponents<SpriteRenderer>(option.gameObject, true))
{
    if (sr.material != null) sr.material.SetInt(PlayerMaterial.MaskLayer, MaskLayer);
}
foreach (var tmp in GetAllComponents<TextMeshPro>(option.gameObject, true))
{
    if (tmp.fontMaterial != null)
    {
        tmp.fontMaterial.SetFloat("_StencilComp", 3f);
        tmp.fontMaterial.SetFloat("_Stencil", MaskLayer);
    }
}

            if (option.LabelBackground != null)
            {
                option.LabelBackground.color = RowCharcoal;
                var bgPos = option.LabelBackground.transform.localPosition;
                option.LabelBackground.transform.localPosition = new Vector3(-2.4f, bgPos.y, 1f);
                option.LabelBackground.transform.localScale = new Vector3(1.6f, 0.8f, 1f);
            }

            if (titleTmp != null)
            {
                titleTmp.text = labelText;
                titleTmp.color = Color.white;
                titleTmp.transform.localPosition = new Vector3(-2.5f, -0.05f, titleTmp.transform.localPosition.z);
                titleTmp.alignment = TextAlignmentOptions.Right;
                titleTmp.enableWordWrapping = false;
                titleTmp.enableAutoSizing = true;
                titleTmp.fontSize = 3.2f;
                titleTmp.fontSizeMax = 3.2f;
                titleTmp.fontSizeMin = 1.1f;
                titleTmp.rectTransform.sizeDelta = new Vector2(4.5f, 1f);
                titleTmp.outlineColor = Color.black;
                titleTmp.outlineWidth = 0.25f;
            }
        }

        private static string FormatFriendlyName(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey)) return rawKey;
            var sb = new System.Text.StringBuilder(rawKey.Length + 8);
            sb.Append(rawKey[0]);
            for (int i = 1; i < rawKey.Length; i++)
            {
                char c = rawKey[i];
                if (char.IsUpper(c) && !char.IsUpper(rawKey[i - 1]) && rawKey[i - 1] != ' ')
                    sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

               internal static bool OnTabChanged(GameSettingMenu menu, int tabNum, bool previewOnly)
        {
            if (_facSettingsTab == null || _facSettingsBtn == null)
                return true;

            _facSettingsTab.gameObject.SetActive(false);
            _facSettingsBtn.SelectButton(false);

            if (tabNum == TabIdFacSettings)
            {
                 if (!_tabPopulated && _facSettingsTab != null && ExpertManagerPlugin.Instance != null)
                {
                    _tabPopulated = true;
                    using (FACPerformanceCore.Scope("LobbySettingsUI.PopulateTab"))
                    {
                        PopulateSettingsTab(menu, _facSettingsTab, ExpertManagerPlugin.Instance.Config);
                    }
                }
                if (menu.PresetsTab != null) menu.PresetsTab.gameObject.SetActive(false);
                if (menu.GameSettingsTab != null) menu.GameSettingsTab.gameObject.SetActive(false);
                if (menu.RoleSettingsTab != null) menu.RoleSettingsTab.gameObject.SetActive(false);

                if (menu.GamePresetsButton != null) menu.GamePresetsButton.SelectButton(false);
                if (menu.GameSettingsButton != null) menu.GameSettingsButton.SelectButton(false);
                if (menu.RoleSettingsButton != null) menu.RoleSettingsButton.SelectButton(false);

                _facSettingsTab.gameObject.SetActive(true);
                _facSettingsBtn.SelectButton(true);

                return false;
            }

            return true;
        }
    
}
    [HarmonyPatch(typeof(GameSettingMenu), nameof(GameSettingMenu.Start))]
    internal static class FACGameSettingMenuStartPatch
    {
        [HarmonyPostfix]
        private static void Postfix(GameSettingMenu __instance)
        {
            try { FACLobbySettingsUI.BuildTabs(__instance); }
            catch (Exception ex) { System.Console.WriteLine("[FAC UI Error]: " + ex); }
        }
    }

    [HarmonyPatch(typeof(GameSettingMenu), nameof(GameSettingMenu.ChangeTab))]
    internal static class FACGameSettingMenuChangeTabPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(GameSettingMenu __instance, [HarmonyArgument(0)] int tabNum, [HarmonyArgument(1)] bool previewOnly)
        {
            return FACLobbySettingsUI.OnTabChanged(__instance, tabNum, previewOnly);
        }
    }

    [HarmonyPatch(typeof(OptionsConsole), nameof(OptionsConsole.CanUse))]
    internal static class FACOptionsConsoleCanUsePatch
    {
        [HarmonyPrefix]
        private static void Prefix(OptionsConsole __instance)
        {
            __instance.HostOnly = false;
        }
    }

    [HarmonyPatch(typeof(LobbyInfoPane), nameof(LobbyInfoPane.Update))]
    internal static class FACTransparentLobbyPanePatch
    {
        private static int _lastCleanedInstanceId;

        [HarmonyPostfix]
        private static void Postfix(LobbyInfoPane __instance)
        {
            if (__instance == null) return;
            int id = __instance.GetInstanceID();
            if (_lastCleanedInstanceId == id) return;
            _lastCleanedInstanceId = id;

            try
            {
                foreach (var sr in FACLobbySettingsUI.GetAllComponents<SpriteRenderer>(__instance.gameObject, true))
                {
                    if (sr.GetComponentInParent<PassiveButton>() != null) continue;
                    string objName = sr.gameObject.name;
                    if (objName.Contains("Icon", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Map", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Player", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Divider", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Line", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (objName.Contains("Back", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Panel", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Box", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Fill", StringComparison.OrdinalIgnoreCase) ||
                        objName.Contains("Frame", StringComparison.OrdinalIgnoreCase) ||
                        objName.Equals("LobbyInfoPane", StringComparison.OrdinalIgnoreCase) ||
                        (sr.color.r < 0.35f && sr.color.g < 0.35f && sr.color.b < 0.35f && sr.color.a > 0.2f))
                    {
                        sr.enabled = false;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC LobbyPane Error]: " + ex.Message);
            }
        }
    }
        [HarmonyPatch]
    internal static class FACGameModeSwitchPatch
    {
        internal static GameModes SavedGameMode = GameModes.Normal;
        private static bool _hasSavedMode;

        [HarmonyPatch(typeof(EndGameManager), nameof(EndGameManager.Start))]
        [HarmonyPostfix]
        private static void OnGameEnd()
        {
            try
            {
                if (!GameState.IsHost || !_hasSavedMode || GameOptionsManager.Instance == null) return;
                if (GameOptionsManager.Instance.currentGameMode != SavedGameMode)
                {
                    GameOptionsManager.Instance.SwitchGameMode(SavedGameMode);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC GameModeSwitch Error]: " + ex.Message);
            }
        }

        [HarmonyPatch(typeof(GameOptionsManager), nameof(GameOptionsManager.SwitchGameMode))]
        [HarmonyPostfix]
        private static void OnSwitchGameMode([HarmonyArgument(0)] GameModes gameMode)
        {
            if (!GameState.IsHost) return;
            SavedGameMode = gameMode;
            _hasSavedMode = true;
        }
    }
}