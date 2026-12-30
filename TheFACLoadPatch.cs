#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC MAIN MENU CUSTOMIZER (v4.1.0)
    //
    //  Intro: Signature.png -> 4 text slides (13 s, 13 s, then up to 10 s each, texts from the cfg) -> OverruleAnimation (or a gavel slam
    //  when the game's own animation is not loaded in the menu) -> menu reveal + buttons + background + music.
    //
    //  Root causes fixed here (see also TheFACFileDownloader.cs / TheFACAssetEngine.cs):
    //    * Textures made by the mod (background, gavel, stamp) had no HideFlags, so Resources.UnloadUnusedAssets (the scene change and
    //      TheFACPerformanceShield) destroyed them: the background and the gavel slam silently had nothing to draw.
    //    * The intro clock used the raw frame time: one lag spike while the menu loads ate whole slides. Now max 100 ms per frame.
    //    * The menu was hidden by scaling guessed objects to zero. Now only the buttons' colliders are switched off while the black
    //      overlay is up (works whatever the objects are called).
    //    * Buttons are read from the PassiveButton members of MainMenuManager itself, not only from guessed names.
    //    * The Overrule prefab was instantiated under a UI canvas (sprites never show there); it is now rendered by its own camera.
    //    * The menu music came from UnityWebRequestMultimedia, which does not work on this runtime; it now uses FACAudioOverride's decoder.
    //
    //  v4.1.0 (from the 2026-10-21 log):
    //    * The "OverruleAnimation" the scan found was JudgeOverruleButton, a UI BUTTON prefab, which was spawned into the menu. Only objects whose name
    //      says overrule / gavel AND is not button-like, and that carry no PassiveButton, are accepted now; otherwise the built-in gavel slam plays.
    //      Every overrule / gavel / slam / smash object and AnimationClip that IS loaded is listed once ([FAC Intro] scan: ...).
    //    * The vanilla floating crewmates (a dozen PlayerParticle clones under MainMenuManager/MainUI/AspectScaler/EjectButtonMenu) were never hidden:
    //      no name rule matched them. They (or their EjectButtonMenu spawner) are switched off and kept off.
    //    * The full-screen rule also hid popup panels (Announcement, CreateGameScreen) and other managers' sprites (AccountManager loading fill,
    //      PrivacyPolicyBlankBG, ConsoleManager). It now only touches VISIBLE sprites under MainMenuManager and skips the popup roots.
    //    * Only some buttons were resized (Stats_CTA and BackButton yes, the big left-panel PlayButton no). The default keyword list now names the
    //      real main buttons and back / code / create / call-to-action buttons are never touched. An old default in the cfg is replaced silently.
    //    * [FAC MenuDump] lists only what is visible now (+ particle-like objects) instead of 80 inactive popup buttons.
    //  Everything is client-side only: no RPC, no network traffic.
    // ============================================================================
    [HarmonyPatch(typeof(global::MainMenuManager), nameof(global::MainMenuManager.Start))]
    public static class FACMainMenuCustomizer
    {
        private const string IntroSection = "Main Menu - Intro";
        private const string LookSection = "Main Menu - Look";

        private const float SignatureFadeIn = 0.8f;
        private const float SignatureHold = 2.2f;
        private const float SignatureFadeOut = 0.6f;
        private const float SignatureSeconds = SignatureFadeIn + SignatureHold + SignatureFadeOut;
        private const float SlideFade = 0.6f;
        private const float MaxFrameStep = 0.1f;      // a lag spike can never advance the intro by more than 100 ms
        private const float MinSkipSeconds = 1.5f;
        private const float RevealFadeSeconds = 0.8f;

        // The names below come from a real [FAC MenuDump] of the 19.0.0 main menu (MainMenuManager's own button members).
        // The two Old* values are what earlier builds wrote into the cfg: a cfg that still holds one of them silently gets the new default
        // (BepInEx keeps the old text forever otherwise, so a changed default would never reach an existing install).
        // IMPORTANT!!! DeactivateMainMenuUI and ActivateMainMenuUI break the mod's recoloring ability DO NOT PUT THEM IN THE LISTS!
        internal const string DefaultButtonKeywords = "playbutton,inventory,shopbutton,acountbutton,accountbutton,newsbutton,settingsbutton,creditsbutton,exitgamebutton,playonline,playlocal,freeplay,howtoplay";
        internal const string DefaultBackdropNames = "BackgroundTexture,FullScreen,Square,EjectButtonMenu,MainMenuBackground,BackgroundFloor,MetalFrame,GridBackground,SpaceVoidParticles,BackgroundParticles,EjectButtonMenu";
        internal const string OldDefaultButtonKeywords = "local,online,freeplay,howtoplay,stats,store,shop,inventory";
        internal const string OldDefaultBackdropNames = "MainMenuBackground,BackgroundFloor,MetalFrame,GridBackground,SpaceVoidParticles,BackgroundParticles";

        // Name parts of the frame / panel behind the main buttons (the sprite's own name and its parent's name are both checked). Sprites BEHIND the buttons are
        // also found by position, see FACMenuLook.RemoveButtonPanel.
        internal const string DefaultPanelWords = "metalframe,metal,frame,border,panelbg,panelbackground,leftpanel,buttonpanel";

        /// <summary>The cfg text of a list entry, or the new default when the entry is empty / still holds the old default.</summary>
        internal static string ResolveList(ConfigEntry<string>? entry, string newDefault, string oldDefault)
        {
            string value = entry != null ? entry.Value : newDefault;
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), oldDefault, StringComparison.OrdinalIgnoreCase)) return newDefault;
            return value;
        }

        private const string DefaultSlide1 = "Hi there! Have you ever wanted to play a <i>fair</i> game? One without <color=#c51111><i>Hackers , Cheaters , exploiters , bots , trolls</i></color> ruining your lobbies? Maybe having your friends help out with hosting while you\'re the host? Not copy pasting rules each time and much more?\n (Ngl this is the closest we can get to what among us might look in the future)";
        private const string DefaultSlide2 = "<size=800%><color=#FFD700>Introducing...</size></color>";
        private const string DefaultSlide3 = " <size=240%><b><color=#6b2fbb>The Final Anti-Cheat</b></color></size> mod!\n\n  Made by <b><i><font=\"LiberationSans SDF\"><color=#6b2fbb>Mastfamus</color></font></i></b> Copyright (C) 2026.";
        private const string DefaultSlide4 = "Now the question is.. Are you ready to take the responsability of becoming a general?\n Good luck on the battlefield!";

        internal static ConfigEntry<string>? Slide1Text;
        internal static ConfigEntry<string>? Slide2Text;
        internal static ConfigEntry<string>? Slide3Text;
        internal static ConfigEntry<string>? Slide4Text;
        internal static ConfigEntry<float>? Slide12Seconds;
        internal static ConfigEntry<float>? Slide34MaxSeconds;
        internal static ConfigEntry<bool>? OverruleFallback;
        internal static ConfigEntry<string>? OverruleCaption;
        internal static ConfigEntry<bool>? ResizeMenuButtons;
        internal static ConfigEntry<float>? MenuButtonScale;
        internal static ConfigEntry<bool>? TintMenuButtons;
        internal static ConfigEntry<string>? MenuButtonKeywords;
        internal static ConfigEntry<string>? HideBackdropObjects;
        internal static ConfigEntry<bool>? DumpMenuHierarchy;
        internal static ConfigEntry<bool>? HideButtonPanel;
        internal static ConfigEntry<string>? ButtonPanelWords;

        public static GameObject? CustomBackgroundObject = null;

        private static global::MainMenuManager? menuHost;
        private static bool configReady;
        private static bool introPlayedThisLaunch;

        internal static void InitConfig(ConfigFile config)
        {
            Slide1Text = config.Bind(IntroSection, "Slide1Text", DefaultSlide1, "Intro slide 1 (shown for Slide12Seconds). Rich text works. Write \\n for a new line. Empty = skip this slide.");
            Slide2Text = config.Bind(IntroSection, "Slide2Text", DefaultSlide2, "Intro slide 2 (shown for Slide12Seconds). Rich text works. Write \\n for a new line. Empty = skip this slide.");
            Slide3Text = config.Bind(IntroSection, "Slide3Text", DefaultSlide3, "Intro slide 3. Shown for a reading-time based duration, never longer than Slide34MaxSeconds. Empty = skip.");
            Slide4Text = config.Bind(IntroSection, "Slide4Text", DefaultSlide4, "Intro slide 4. Shown for a reading-time based duration, never longer than Slide34MaxSeconds. Empty = skip.");
            Slide12Seconds = config.Bind(IntroSection, "Slide12Seconds", 10f, "Seconds the 1st and 2nd slide stay on screen (fades included).");
            Slide34MaxSeconds = config.Bind(IntroSection, "Slide34MaxSeconds", 6f, "Maximum seconds for the 3rd and 4th slide (short texts are shown for less).");
            OverruleFallback = config.Bind(IntroSection, "OverruleFallback", true, "True = when the game's OverruleAnimation is not available in the main menu, play a built-in gavel slam instead.");
            OverruleCaption = config.Bind(IntroSection, "OverruleCaption", "OVERRULED", "Caption of the built-in gavel slam. Empty = no caption.");

            ResizeMenuButtons = config.Bind(LookSection, "ResizeMenuButtons", true, "True = resize (and tint) the main menu buttons.");
            MenuButtonScale = config.Bind(LookSection, "MenuButtonScale", 0.78f, "Scale of the main menu buttons (1 = vanilla size).");
            TintMenuButtons = config.Bind(LookSection, "TintMenuButtons", true, "True = tint the main menu buttons purple.");
            MenuButtonKeywords = config.Bind(LookSection, "MenuButtonKeywords", DefaultButtonKeywords, "Comma separated name parts that select the main menu buttons to resize / tint (see the [FAC MenuDump] lines in LogOutput.log for the real names). Back / code / create buttons are never touched.");
            HideBackdropObjects = config.Bind(LookSection, "HideBackdropObjects", DefaultBackdropNames, "Comma separated names of vanilla main-menu objects to switch off when a custom background is shown (visible full-screen sprites are also detected automatically). EjectButtonMenu is the floating crewmates.");
            HideButtonPanel = config.Bind(LookSection, "HideButtonPanel", true, "True = remove the grey metal frame and the panel behind the main menu buttons (Play, Inventory, Shop, News, Account, Settings, Quit, Credits). Only the pictures are switched off, the buttons stay.");
            ButtonPanelWords = config.Bind(LookSection, "ButtonPanelWords", DefaultPanelWords, "Comma separated name parts (of the sprite or of its parent) that mark a frame / panel sprite overlapping the main buttons. Sprites BEHIND the buttons are also found by position. The [FAC MenuLook] lines in LogOutput.log list what was hidden and what was kept.");
            DumpMenuHierarchy = config.Bind(LookSection, "DumpMenuHierarchy", false, "True = print the main menu's cameras, buttons and big sprites to LogOutput.log once per launch ([FAC MenuDump]). Turn off when everything works.");

            TheFACCloudEngine.InitConfig(config);
            configReady = true;
        }

        internal static void EnsureConfig()
        {
            if (configReady) return;
            try
            {
                var config = ExpertManagerPlugin.Instance != null ? ExpertManagerPlugin.Instance.Config : null;
                if (config != null) InitConfig(config);
            }
            catch (Exception ex) { System.Console.WriteLine("[FAC Menu]: config binding failed: " + ex.Message); }
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        public static void Postfix(global::MainMenuManager __instance)
        {
            if (__instance == null) return;

            try
            {
                EnsureConfig();
                menuHost = __instance;
                CustomBackgroundObject = null; // the old one died with the previous menu scene
                FACMenuLook.ResetForNewMenu();

                FACModStampLoader.ShowNow(); // vanilla ModManager stamp (TheFACModManagerPatch swaps in the custom texture)
                TheFACCloudEngine.EnsureBackgroundLoaded();
                FACMenuLook.ApplyBackground(__instance); // does nothing until the texture exists; the downloader calls EnsureBackgroundLayer later

                bool playIntro = !introPlayedThisLaunch && (ExpertManagerPlugin.PlayIntro == null || ExpertManagerPlugin.PlayIntro.Value);
                bool started;
                if (playIntro)
                {
                    introPlayedThisLaunch = true;
                    started = FACIl2Cpp.Run(__instance, CoPlayFACIntroSequence(__instance));
                    if (started) FACIl2Cpp.Run(__instance, CoInputWatchdog(150f));
                }
                else
                {
                    started = FACIl2Cpp.Run(__instance, CoRevealWithoutIntro(__instance));
                }

                if (!started) FinishReveal(__instance); // coroutines unavailable: never leave the menu un-styled
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[THE FAC UI ERROR]: Initialization matrix failed: " + ex.Message);
            }
        }

        /// <summary>The mod stamp is drawn by the vanilla ModManager stamp (TheFACModManagerPatch). Kept because the downloader still calls it.</summary>
        public static void AddStampIfAvailable() { }

        /// <summary>Called by the downloader (and the Postfix) whenever the background texture may have become available. Safe at any time.</summary>
        internal static void EnsureBackgroundLayer()
        {
            try
            {
                if (menuHost == null) return;
                FACMenuLook.ApplyBackground(menuHost);
            }
            catch { }
        }

        private static void FinishReveal(global::MainMenuManager host)
        {
            FACMenuLook.RestoreMenuInput();
            TheFACAssetEngine.SuppressJukebox = false;

            try { FACMenuLook.ApplyAll(host); }
            catch (Exception ex) { System.Console.WriteLine("[FAC Menu]: applying the menu look failed: " + ex.Message); }

            try { TheFACAssetEngine.StartMainMenuMusic(host); }
            catch (Exception ex) { System.Console.WriteLine("[FAC Menu]: starting the menu music failed: " + ex.Message); }
        }

        private static IEnumerator CoRevealWithoutIntro(global::MainMenuManager host)
        {
            float waited = 0f;
            while (waited < 0.5f)
            {
                waited += Mathf.Min(Time.unscaledDeltaTime, MaxFrameStep);
                yield return null;
            }

            FinishReveal(host);
            yield return new WaitForSeconds(1.5f);
            FACMenuLook.ReapplyButtons(host);
        }

        // Safety net: whatever happens inside the intro, the menu's buttons come back
        private static IEnumerator CoInputWatchdog(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            FACMenuLook.RestoreMenuInput();
            TheFACAssetEngine.SuppressJukebox = false;
        }

        // ============================================================================
        //  BOOT INTRO
        //  Signature.png -> slides -> Overrule -> reveal.  Space / Enter / Esc / any key / a tap skips it (after the first 1.5 s).
        //  Switch it off with PlayIntro = false in the cfg.
        // ============================================================================
        private sealed class IntroSlide
        {
            public string Text = "";
            public float Seconds;
            public float Start;
        }

        private static string ReadText(ConfigEntry<string>? entry, string fallback)
        {
            string value = entry != null ? entry.Value : fallback;
            return (value ?? string.Empty).Replace("\\n", "\n");
        }

        private static List<IntroSlide> BuildSlides(float startOffset)
        {
            float fixedSeconds = Mathf.Clamp(Slide12Seconds != null ? Slide12Seconds.Value : 10f, 4f, 60f);
            float maxSeconds = Mathf.Clamp(Slide34MaxSeconds != null ? Slide34MaxSeconds.Value : 6f, 3f, 60f);

            var list = new List<IntroSlide>();
            AddSlide(list, ReadText(Slide1Text, DefaultSlide1), fixedSeconds);
            AddSlide(list, ReadText(Slide2Text, DefaultSlide2), fixedSeconds);
            AddSlide(list, ReadText(Slide3Text, DefaultSlide3), ReadingSeconds(ReadText(Slide3Text, DefaultSlide3), maxSeconds));
            AddSlide(list, ReadText(Slide4Text, DefaultSlide4), ReadingSeconds(ReadText(Slide4Text, DefaultSlide4), maxSeconds));

            float t = startOffset;
            foreach (IntroSlide slide in list)
            {
                slide.Start = t;
                t += slide.Seconds;
            }
            return list;
        }

        private static void AddSlide(List<IntroSlide> list, string text, float seconds)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            list.Add(new IntroSlide { Text = text, Seconds = seconds });
        }

        // about 16 characters per second plus 3 s, at least 5 s, never more than the cfg maximum
        private static float ReadingSeconds(string text, float maxSeconds)
        {
            float wanted = 3f + text.RemoveHtmlTags().Length / 16f;
            return Mathf.Min(maxSeconds, Mathf.Max(Mathf.Min(5f, maxSeconds), wanted));
        }

        private static bool SkipPressed()
        {
            try
            {
                if (Input.anyKeyDown) return true;
                for (int i = 0; i < Input.touchCount; i++)
                {
                    if (Input.GetTouch(i).phase == TouchPhase.Began) return true;
                }
            }
            catch { }
            return false;
        }

        private static float FadeAlpha(float clock, float start, float fadeIn, float hold, float fadeOut)
        {
            float local = clock - start;
            if (local < 0f) return 0f;
            if (local < fadeIn) return local / fadeIn;
            local -= fadeIn;
            if (local < hold) return 1f;
            local -= hold;
            if (local < fadeOut) return 1f - local / fadeOut;
            return 0f;
        }

        private static IEnumerator CoPlayFACIntroSequence(global::MainMenuManager host)
        {
            TheFACAssetEngine.SuppressJukebox = true; // the jukebox must not start a track under the intro
            FACIntroUi? ui = TryBuildIntroUi();
            FACMenuLook.BlockMenuInput(host);

            bool skipped = false;
            FACOverruleRun? overrule = null;

            try
            {
                // ---- stage A: signature + text slides, one clock that never advances more than MaxFrameStep per frame ----
                bool hasSignature = ui != null && ui.SignatureGroup != null;
                float signatureEnd = hasSignature ? SignatureSeconds : 0f;
                List<IntroSlide> slides = BuildSlides(signatureEnd);
                float stageAEnd = signatureEnd;
                if (slides.Count > 0) stageAEnd = slides[slides.Count - 1].Start + slides[slides.Count - 1].Seconds;
                System.Console.WriteLine($"[FAC Intro]: {slides.Count} text slide(s), stage A lasts {stageAEnd:0.#} s (any key / tap skips it).");

                float clock = 0f;
                IntroSlide? shown = null;
                while (ui != null && clock < stageAEnd)
                {
                    clock += Mathf.Min(Time.unscaledDeltaTime, MaxFrameStep);
                    if (clock > MinSkipSeconds && SkipPressed()) { skipped = true; break; }

                    shown = UpdateStageA(ui, slides, clock, hasSignature, shown);
                    yield return null;
                }

                // ---- stage B: the Overrule animation (or the gavel slam) ----
                if (ui != null && !skipped)
                {
                    ui.TextGroup.alpha = 0f;
                    if (ui.SignatureGroup != null) ui.SignatureGroup.alpha = 0f;

                    overrule = FACOverruleRun.Begin(ui);
                    if (overrule != null)
                    {
                        float t = 0f;
                        while (t < overrule.Duration)
                        {
                            t += Mathf.Min(Time.unscaledDeltaTime, MaxFrameStep);
                            if (t > 0.8f && SkipPressed()) break;
                            overrule.Update(t);
                            yield return null;
                        }
                        overrule.Cleanup();
                    }
                }

                // ---- stage C: reveal (the look is applied while the screen is still black, then the overlay fades out) ----
                FinishReveal(host);

                if (ui != null)
                {
                    float fade = 0f;
                    while (fade < RevealFadeSeconds)
                    {
                        fade += Mathf.Min(Time.unscaledDeltaTime, MaxFrameStep);
                        try { ui.RootGroup.alpha = 1f - Mathf.Clamp01(fade / RevealFadeSeconds); } catch { }
                        yield return null;
                    }
                    DestroyIntroUi(ui);
                    ui = null;
                }
            }
            finally
            {
                // runs even when something above throws: the menu must never stay locked / covered
                FACMenuLook.RestoreMenuInput();
                TheFACAssetEngine.SuppressJukebox = false;
                if (overrule != null) overrule.Cleanup();
                if (ui != null) DestroyIntroUi(ui);
            }

            yield return new WaitForSeconds(1.5f);
            FACMenuLook.ReapplyButtons(host);
        }

        private static IntroSlide? UpdateStageA(FACIntroUi ui, List<IntroSlide> slides, float clock, bool hasSignature, IntroSlide? shown)
        {
            try
            {
                if (hasSignature && ui.SignatureGroup != null)
                    ui.SignatureGroup.alpha = FadeAlpha(clock, 0f, SignatureFadeIn, SignatureHold, SignatureFadeOut);

                IntroSlide? active = null;
                foreach (IntroSlide slide in slides)
                {
                    if (clock >= slide.Start && clock < slide.Start + slide.Seconds) { active = slide; break; }
                }

                if (active == null)
                {
                    ui.TextGroup.alpha = 0f;
                    return shown;
                }

                if (!ReferenceEquals(active, shown))
                {
                    ui.Text.text = active.Text;
                    shown = active;
                }
                ui.TextGroup.alpha = FadeAlpha(clock, active.Start, SlideFade, active.Seconds - 2f * SlideFade, SlideFade);
            }
            catch { }
            return shown;
        }

        private static void DestroyIntroUi(FACIntroUi ui)
        {
            try { if (ui.Root != null) UnityEngine.Object.Destroy(ui.Root); }
            catch { }
        }

        private static FACIntroUi? TryBuildIntroUi()
        {
            try
            {
                var ui = new FACIntroUi();
                ui.Root = new GameObject("FAC_IntroOverlay");
                ui.Root.AddComponent<RectTransform>();
                var canvas = ui.Root.AddComponent<Canvas>();
                canvas.renderMode = UnityEngine.RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32000;
                var scaler = ui.Root.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 0.5f;
                ui.RootGroup = ui.Root.AddComponent<CanvasGroup>();
                ui.RootGroup.alpha = 1f;

                // black backdrop (a RawImage without a texture draws a flat quad in its colour)
                var black = new GameObject("Black");
                black.transform.SetParent(ui.Root.transform, false);
                FACIntroUi.Stretch(black.AddComponent<RectTransform>());
                black.AddComponent<RawImage>().color = Color.black;

                // everything that may shake lives in Content
                var contentObj = new GameObject("Content");
                contentObj.transform.SetParent(ui.Root.transform, false);
                ui.Content = contentObj.AddComponent<RectTransform>();
                FACIntroUi.Stretch(ui.Content);

                // Signature.png from TheFAC_Data (optional: no file = that phase is simply skipped)
                Texture2D? signature = AmongUsPCMod.TheFACAssetEngine.LoadLocalTexture("Signature.png");
                if (signature != null)
                {
                    var sigObj = new GameObject("Signature");
                    sigObj.transform.SetParent(ui.Content, false);
                    var sigRect = sigObj.AddComponent<RectTransform>();
                    sigRect.anchorMin = sigRect.anchorMax = new Vector2(0.5f, 0.5f);
                    sigRect.pivot = new Vector2(0.5f, 0.5f);
                    float scale = Mathf.Min(1000f / signature.width, 520f / signature.height);
                    sigRect.sizeDelta = new Vector2(signature.width * scale, signature.height * scale);
                    sigRect.anchoredPosition = Vector2.zero;
                    sigObj.AddComponent<RawImage>().texture = signature;
                    ui.SignatureGroup = sigObj.AddComponent<CanvasGroup>();
                    ui.SignatureGroup.alpha = 0f;
                }

                var textObj = new GameObject("Text");
                textObj.transform.SetParent(ui.Content, false);
                var textRect = textObj.AddComponent<RectTransform>();
                textRect.anchorMin = textRect.anchorMax = new Vector2(0.5f, 0.5f);
                textRect.pivot = new Vector2(0.5f, 0.5f);
                textRect.sizeDelta = new Vector2(1500f, 700f);
                textRect.anchoredPosition = Vector2.zero;

                ui.Text = textObj.AddComponent<TextMeshProUGUI>();
                ui.Text.alignment = TextAlignmentOptions.Center;
                ui.Text.fontSize = 42f;
                ui.Text.fontStyle = FontStyles.Bold;
                ui.Text.color = Color.white;
                ui.Text.enableAutoSizing = true; // texts from the cfg can be any length
                ui.Text.fontSizeMin = 20f;
                ui.Text.fontSizeMax = 42f;
                ui.Text.text = string.Empty;
                try
                {
                    // borrow the game's own font asset so the text isn't drawn with TMP's built-in default
                    var template = UnityEngine.Object.FindObjectOfType<TextMeshPro>();
                    if (template != null && template.font != null) ui.Text.font = template.font;
                }
                catch { }

                ui.TextGroup = textObj.AddComponent<CanvasGroup>();
                ui.TextGroup.alpha = 0f;
                return ui;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Intro]: Could not build the intro overlay, skipping it: " + ex.Message);
                return null;
            }
        }
    }

    internal sealed class FACIntroUi
    {
        public GameObject Root = null!;
        public CanvasGroup RootGroup = null!;
        public RectTransform Content = null!;
        public CanvasGroup? SignatureGroup;
        public CanvasGroup TextGroup = null!;
        public TextMeshProUGUI Text = null!;

        internal static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }

    // ============================================================================
    //  OVERRULE OUTRO
    //  1) the game's own OverruleAnimation, when it can be found. A sprite based prefab is spawned far away from the menu and rendered by
    //     its own camera into a RenderTexture that is shown on the black overlay (instantiating it under a UI canvas is why it never showed).
    //  2) otherwise (cfg OverruleFallback) a built-in gavel slam: gavel image, white flash, screen shake and a caption.
    // ============================================================================
    internal sealed class FACOverruleRun
    {
        private const string Tag = "[FAC Intro]: ";

        internal float Duration = 3.6f;

        private readonly FACIntroUi ui;
        private bool isReal;
        private bool cleaned;

        private GameObject? spawned;
        private GameObject? cameraObject;
        private GameObject? viewObject;
        private Camera? renderCamera;
        private RenderTexture? renderTexture;

        private GameObject? flashObject;
        private GameObject? gavelObject;
        private GameObject? captionObject;
        private RawImage? flash;
        private RawImage? gavelImage;
        private RectTransform? gavelRect;
        private TextMeshProUGUI? caption;

        private FACOverruleRun(FACIntroUi owner) { ui = owner; }

        internal static FACOverruleRun? Begin(FACIntroUi ui)
        {
            try
            {
                FACOverruleRun? real = CreateReal(ui);
                if (real != null) return real;
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "OverruleAnimation failed, using the fallback: " + ex.Message); }

            bool allowFallback = FACMainMenuCustomizer.OverruleFallback == null || FACMainMenuCustomizer.OverruleFallback.Value;
            if (!allowFallback) return null;

            try { return CreateFallback(ui); }
            catch (Exception ex)
            {
                System.Console.WriteLine(Tag + "the gavel slam could not be built: " + ex.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------ real prefab
        private static FACOverruleRun? CreateReal(FACIntroUi ui)
        {
            GameObject? prefab = FindPrefab(out string how);
            if (prefab == null)
            {
                System.Console.WriteLine(Tag + "OverruleAnimation is not loaded in the main menu (checked Resources paths and every loaded object); using the built-in gavel slam.");
                return null;
            }
            System.Console.WriteLine(Tag + "OverruleAnimation found via " + how + ".");

            // belt and braces: whatever the name said, a prefab that carries buttons is a UI element, not a cutscene
            if (HasUiControls(prefab))
            {
                System.Console.WriteLine(Tag + "that prefab contains buttons, so it is a UI element and not the animation; using the built-in gavel slam.");
                return null;
            }

            var run = new FACOverruleRun(ui) { isReal = true };
            try
            {
                if (prefab.GetComponent<RectTransform>() != null)
                {
                    // UI based prefab: it belongs on the overlay canvas
                    run.spawned = GameObject.Instantiate(prefab, ui.Root.transform);
                    run.spawned.SetActive(true);
                }
                else
                {
                    var origin = new Vector3(5000f, 5000f, 0f); // nowhere near the menu, so only the private camera sees it
                    run.spawned = GameObject.Instantiate(prefab);
                    run.spawned.transform.position = origin;
                    run.spawned.SetActive(true);

                    run.cameraObject = new GameObject("FAC_OverruleCamera");
                    run.cameraObject.transform.position = origin + new Vector3(0f, 0f, -10f);
                    run.renderCamera = run.cameraObject.AddComponent<Camera>();
                    run.renderCamera.orthographic = true;
                    run.renderCamera.orthographicSize = 3f;
                    run.renderCamera.nearClipPlane = 0.1f;
                    run.renderCamera.farClipPlane = 50f;
                    run.renderCamera.clearFlags = CameraClearFlags.SolidColor;
                    run.renderCamera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                    run.renderCamera.cullingMask = -1;
                    run.renderCamera.depth = 100f;
                    run.renderTexture = new RenderTexture(1920, 1080, 16);
                    run.renderCamera.targetTexture = run.renderTexture;

                    run.viewObject = new GameObject("FAC_OverruleView");
                    run.viewObject.transform.SetParent(ui.Content, false);
                    FACIntroUi.Stretch(run.viewObject.AddComponent<RectTransform>());
                    var raw = run.viewObject.AddComponent<RawImage>();
                    raw.texture = run.renderTexture;
                    raw.raycastTarget = false;
                }

                float longest = 0f;
                foreach (Animator animator in FACIl2Cpp.GetChildren<Animator>(run.spawned, true))
                {
                    float length = FACIl2Cpp.LongestClipLength(animator);
                    if (length > longest) longest = length;
                }
                run.Duration = Mathf.Clamp(longest > 0f ? longest + 0.3f : 3.5f, 2.5f, 8f);
                return run;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine(Tag + "could not spawn the OverruleAnimation: " + ex.Message);
                run.Cleanup();
                return null;
            }
        }

        // Names that mean "a UI control / part of the meeting screen", never the cutscene. The old scan took the first object whose name merely
        // CONTAINED "overrule": that was the Judge's JudgeOverruleButton prefab (a button), which was then spawned into the main menu.
        private static readonly string[] NotAnimationWords =
        {
            "button", "vote", "plate", "area", "popup", "label", "icon", "tooltip", "preview", "highlight", "shadow", "text", "counter"
        };

        private static bool IsAnimationLikeName(string name)
        {
            string lower = (name ?? string.Empty).ToLowerInvariant();
            foreach (string word in NotAnimationWords)
            {
                if (lower.Contains(word)) return false;
            }
            return lower.Contains("overrule") || lower.Contains("gavel");
        }

        private static bool HasUiControls(GameObject candidate)
        {
            try
            {
                if (candidate.GetComponent<PassiveButton>() != null) return true;
                foreach (PassiveButton button in FACIl2Cpp.GetChildren<PassiveButton>(candidate, true))
                {
                    if (button != null) return true;
                }
            }
            catch { }
            return false;
        }

        private static GameObject? FindPrefab(out string how)
        {
            how = string.Empty;
            foreach (string path in new[] { "EndGame/OverruleAnimation", "Fx/OverruleAnimation", "Prefabs/OverruleAnimation", "UI/OverruleAnimation", "Animations/OverruleAnimation", "OverruleAnimation" })
            {
                try
                {
                    GameObject? loaded = Resources.Load<GameObject>(path);
                    if (loaded != null && !HasUiControls(loaded)) { how = $"Resources.Load(\"{path}\")"; return loaded; }
                }
                catch { }
            }

            GameObject? best = null;
            bool bestExact = false, bestAsset = false;
            string bestName = string.Empty;
            int logged = 0;
            var seen = new HashSet<string>();
            try
            {
                foreach (GameObject candidate in FACIl2Cpp.FindAllLoaded<GameObject>())
                {
                    if (candidate == null) continue;
                    string name = candidate.name ?? string.Empty;
                    if (name.EndsWith("(Clone)", StringComparison.Ordinal)) continue;

                    string lowerName = name.ToLowerInvariant();
                    bool interesting = lowerName.Contains("overrule") || lowerName.Contains("gavel") || lowerName.Contains("slam") || lowerName.Contains("smash");
                    if (!interesting) continue;

                    bool asset = false;
                    try { asset = !candidate.scene.IsValid(); } catch { }

                    bool animationLike = IsAnimationLikeName(name);
                    bool controls = animationLike && HasUiControls(candidate);
                    bool usable = animationLike && !controls;

                    // one line per distinct name: the interop lists every prefab instance again and again
                    if (seen.Add(name + (asset ? "|asset" : "|scene")) && logged++ < 14)
                        System.Console.WriteLine(Tag + $"scan: '{name}' ({(asset ? "prefab asset" : "scene object")}) -> {(usable ? "usable" : "rejected (UI control / not an animation)")}");

                    if (!usable) continue;

                    bool exact = name == "OverruleAnimation";
                    if (best == null || (exact && !bestExact) || (exact == bestExact && asset && !bestAsset))
                    {
                        best = candidate; bestExact = exact; bestAsset = asset; bestName = name;
                    }
                }
            }
            catch { }

            // animation CLIPS with those words are only logged: they tell which prefab really carries the gavel animation
            try
            {
                int clips = 0;
                var seenClips = new HashSet<string>();
                foreach (AnimationClip clip in FACIl2Cpp.FindAllLoaded<AnimationClip>())
                {
                    if (clip == null) continue;
                    string clipName = clip.name ?? string.Empty;
                    string lowerClip = clipName.ToLowerInvariant();
                    if (!(lowerClip.Contains("overrule") || lowerClip.Contains("gavel") || lowerClip.Contains("slam") || lowerClip.Contains("smash"))) continue;
                    if (seenClips.Add(clipName) && clips++ < 8)
                        System.Console.WriteLine(Tag + $"scan: AnimationClip '{clipName}' ({clip.length:0.##} s) is loaded.");
                }
            }
            catch { }

            if (best != null)
            {
                how = $"scan of loaded objects ('{bestName}', {(bestAsset ? "prefab asset" : "scene object")})";
                return best;
            }

            return null;
        }

        // ------------------------------------------------------------------ built-in gavel slam
        private static FACOverruleRun? CreateFallback(FACIntroUi ui)
        {
            var run = new FACOverruleRun(ui) { Duration = 3.6f };

            Texture2D? gavelTexture = TheFACAssetEngine.GavelCursorTexture;
            if (gavelTexture != null)
            {
                run.gavelObject = new GameObject("FAC_Gavel");
                run.gavelObject.transform.SetParent(ui.Content, false);
                run.gavelRect = run.gavelObject.AddComponent<RectTransform>();
                run.gavelRect.anchorMin = run.gavelRect.anchorMax = new Vector2(0.5f, 0.5f);
                run.gavelRect.pivot = new Vector2(0.5f, 0.5f);
                float scale = 420f / Mathf.Max(1, Mathf.Max(gavelTexture.width, gavelTexture.height));
                run.gavelRect.sizeDelta = new Vector2(gavelTexture.width * scale, gavelTexture.height * scale);
                run.gavelRect.anchoredPosition = new Vector2(0f, 110f);
                run.gavelImage = run.gavelObject.AddComponent<RawImage>();
                run.gavelImage.texture = gavelTexture;
                run.gavelImage.raycastTarget = false;
                run.gavelImage.color = new Color(1f, 1f, 1f, 0f);
            }
            else
            {
                System.Console.WriteLine(Tag + "Gavelcursor.png is not available, the slam plays without the gavel image.");
            }

            string text = FACMainMenuCustomizer.OverruleCaption != null ? FACMainMenuCustomizer.OverruleCaption.Value : "OVERRULED";
            if (!string.IsNullOrWhiteSpace(text))
            {
                run.captionObject = new GameObject("FAC_OverruleCaption");
                run.captionObject.transform.SetParent(ui.Content, false);
                var rect = run.captionObject.AddComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = new Vector2(1600f, 220f);
                rect.anchoredPosition = new Vector2(0f, -280f);
                run.caption = run.captionObject.AddComponent<TextMeshProUGUI>();
                run.caption.alignment = TextAlignmentOptions.Center;
                run.caption.fontSize = 120f;
                run.caption.fontStyle = FontStyles.Bold;
                run.caption.color = new Color(0.66f, 0.3f, 1f, 0f);
                run.caption.text = text;
                try { if (ui.Text != null && ui.Text.font != null) run.caption.font = ui.Text.font; } catch { }
            }

            run.flashObject = new GameObject("FAC_Flash");
            run.flashObject.transform.SetParent(ui.Root.transform, false);
            FACIntroUi.Stretch(run.flashObject.AddComponent<RectTransform>());
            run.flash = run.flashObject.AddComponent<RawImage>();
            run.flash.color = new Color(1f, 1f, 1f, 0f);
            run.flash.raycastTarget = false;

            System.Console.WriteLine(Tag + "playing the built-in gavel slam.");
            return run;
        }

        internal void Update(float t)
        {
            if (cleaned || isReal) return; // the real animation plays itself

            try
            {
                const float windup = 0.55f;
                const float slam = 0.12f;
                const float impact = windup + slam;
                float outStart = Duration - 0.7f;
                float globalAlpha = t < outStart ? 1f : Mathf.Clamp01(1f - (t - outStart) / 0.7f);

                if (gavelRect != null && gavelImage != null)
                {
                    float angle, scale, alpha;
                    if (t < windup)
                    {
                        float k = Mathf.SmoothStep(0f, 1f, t / windup);
                        angle = Mathf.Lerp(35f, -25f, k);
                        scale = Mathf.Lerp(1.9f, 1.35f, k);
                        alpha = k;
                    }
                    else if (t < impact)
                    {
                        float k = (t - windup) / slam;
                        k *= k; // the slam accelerates
                        angle = Mathf.Lerp(-25f, 18f, k);
                        scale = Mathf.Lerp(1.35f, 1f, k);
                        alpha = 1f;
                    }
                    else
                    {
                        angle = 18f;
                        scale = 1f + 0.05f * Mathf.Max(0f, 1f - (t - impact) * 6f);
                        alpha = 1f;
                    }
                    gavelRect.localRotation = Quaternion.Euler(0f, 0f, angle);
                    gavelRect.localScale = new Vector3(scale, scale, 1f);
                    gavelImage.color = new Color(1f, 1f, 1f, alpha * globalAlpha);
                }

                if (flash != null)
                {
                    float f = t >= impact ? Mathf.Clamp01(1f - (t - impact) / 0.45f) : 0f;
                    flash.color = new Color(1f, 1f, 1f, f * 0.85f);
                }

                float shakeT = t - impact;
                if (shakeT >= 0f && shakeT < 0.55f)
                {
                    float amp = 22f * (1f - shakeT / 0.55f);
                    ui.Content.anchoredPosition = new Vector2(UnityEngine.Random.Range(-amp, amp), UnityEngine.Random.Range(-amp, amp));
                }
                else
                {
                    ui.Content.anchoredPosition = Vector2.zero;
                }

                if (caption != null)
                {
                    float k = t >= impact ? Mathf.Clamp01((t - impact) / 0.25f) : 0f;
                    float s = Mathf.Lerp(1.7f, 1f, Mathf.SmoothStep(0f, 1f, k));
                    caption.rectTransform.localScale = new Vector3(s, s, 1f);
                    caption.color = new Color(0.66f, 0.3f, 1f, k * globalAlpha);
                }
            }
            catch { }
        }

        internal void Cleanup()
        {
            if (cleaned) return;
            cleaned = true;

            try { if (ui.Content != null) ui.Content.anchoredPosition = Vector2.zero; } catch { }
            try { if (renderCamera != null) renderCamera.targetTexture = null; } catch { }
            Kill(viewObject); Kill(cameraObject); Kill(spawned);
            Kill(flashObject); Kill(gavelObject); Kill(captionObject);
            try
            {
                if (renderTexture != null)
                {
                    renderTexture.Release();
                    UnityEngine.Object.Destroy(renderTexture);
                }
            }
            catch { }
        }

        private static void Kill(GameObject? target)
        {
            try { if (target != null) UnityEngine.Object.Destroy(target); }
            catch { }
        }
    }

    // ============================================================================
    //  MENU LOOK: input lock during the intro, custom background (world-space sprite), main menu buttons, diagnostics.
    //  Nothing here depends on guessed object names alone: buttons come from MainMenuManager's own PassiveButton members, vanilla
    //  backdrops are found by size, and [FAC MenuDump] lists the real names in LogOutput.log so they can be put into the cfg.
    // ============================================================================
    internal static class FACMenuLook
    {
        private const string Tag = "[FAC MenuLook]: ";
        private const int BackgroundSortingOrder = -32000;

        private static GameObject? backgroundObject;
        private static SpriteRenderer? backgroundRenderer;
        private static Sprite? backgroundSprite;
        private static Texture2D? backgroundSpriteSource;
        private static int keeperObjectId;
        private static bool loggedWaiting;
        private static bool dumped;

        private static readonly HashSet<int> hiddenIds = new HashSet<int>();
        private static readonly List<SpriteRenderer> hiddenList = new List<SpriteRenderer>();
        private static readonly Dictionary<int, Vector3> originalScales = new Dictionary<int, Vector3>();
        private static readonly List<Collider2D> blockedColliders = new List<Collider2D>();

        internal static void ResetForNewMenu()
        {
            backgroundObject = null;
            backgroundRenderer = null;
            keeperObjectId = 0;
            loggedWaiting = false;
            hiddenIds.Clear();
            hiddenList.Clear();
            hiddenObjects.Clear();
            originalScales.Clear();
            blockedColliders.Clear();
            panelHidden.Clear();
            panelHiddenIds.Clear();
            panelReported = false;
            panelKeeperHostId = 0;
        }

        internal static void ApplyAll(global::MainMenuManager host)
        {
            ApplyBackground(host);
            RemoveButtonPanel(host);
            StartPanelKeeper(host);
            ApplyButtons(host);
            if (FACMainMenuCustomizer.DumpMenuHierarchy != null && FACMainMenuCustomizer.DumpMenuHierarchy.Value && !dumped)
            {
                dumped = true;
                DumpHierarchy(host);
            }
        }

        internal static void ReapplyButtons(global::MainMenuManager host)
        {
            try { if (host != null) ApplyButtons(host); }
            catch { }
        }

        // ------------------------------------------------------------------ scene helpers
        internal static List<T> SceneComponents<T>(Scene scene) where T : Component
        {
            var list = new List<T>();
            try
            {
                foreach (T item in FACIl2Cpp.FindAllLoaded<T>())
                {
                    try { if (item != null && item.gameObject.scene.handle == scene.handle) list.Add(item); }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        internal static List<GameObject> SceneGameObjects(Scene scene)
        {
            var list = new List<GameObject>();
            try
            {
                foreach (GameObject go in FACIl2Cpp.FindAllLoaded<GameObject>())
                {
                    try { if (go != null && go.scene.handle == scene.handle) list.Add(go); }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        internal static string GetPath(Transform? t)
        {
            if (t == null) return "?";
            var parts = new List<string>();
            for (int guard = 0; t != null && guard < 16; guard++)
            {
                parts.Add(t.name);
                t = t.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static Camera? FindMenuCamera(Scene scene)
        {
            try
            {
                Camera? main = Camera.main;
                if (main != null && main.enabled) return main;
                foreach (Camera cam in SceneComponents<Camera>(scene))
                {
                    if (cam != null && cam.enabled && cam.orthographic) return cam;
                }
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ input lock (only the colliders, nothing is moved or scaled)
        internal static void BlockMenuInput(global::MainMenuManager host)
        {
            blockedColliders.Clear();
            try
            {
                Scene scene = host.gameObject.scene;
                var seen = new HashSet<int>();
                foreach (PassiveButton button in SceneComponents<PassiveButton>(scene))
                {
                    foreach (Collider2D collider in FACIl2Cpp.GetChildren<Collider2D>(button.gameObject, true))
                    {
                        if (collider == null || !collider.enabled || !seen.Add(collider.GetInstanceID())) continue;
                        collider.enabled = false;
                        blockedColliders.Add(collider);
                    }
                }
                System.Console.WriteLine(Tag + $"menu input locked for the intro ({blockedColliders.Count} collider(s)).");
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "could not lock the menu input: " + ex.Message); }
        }

        internal static void RestoreMenuInput()
        {
            if (blockedColliders.Count == 0) return;
            foreach (Collider2D collider in blockedColliders)
            {
                try { if (collider != null) collider.enabled = true; }
                catch { }
            }
            System.Console.WriteLine(Tag + $"menu input restored ({blockedColliders.Count} collider(s)).");
            blockedColliders.Clear();
        }

        // ------------------------------------------------------------------ background
        internal static void ApplyBackground(global::MainMenuManager host)
        {
            try
            {
                if (!TheFACCloudEngine.CustomBackgroundEnabled) return;

                Texture2D? texture = TheFACCloudEngine.CachedActiveBackgroundTexture;
                if (texture == null)
                {
                    if (!loggedWaiting)
                    {
                        loggedWaiting = true;
                        System.Console.WriteLine(Tag + $"background '{TheFACCloudEngine.ActiveBackgroundName}' is not loaded yet (the downloader will call back when it is).");
                    }
                    return;
                }

                Scene scene = host.gameObject.scene;
                Camera? cam = FindMenuCamera(scene);
                if (cam == null) { System.Console.WriteLine(Tag + "no camera found for the background."); return; }

                HideVanillaBackdrops(scene, cam);
                EnsureBackgroundObject(host, texture, cam);
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "custom background failed: " + ex.Message); }
        }

        private static bool LooksLikeOverlay(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("tint") || lower.Contains("fade") || lower.Contains("mask") || lower.Contains("shadow") || lower.Contains("vignette") || lower.StartsWith("fac_");
        }

        // Popups and the other managers that sit next to the menu. A full-screen sprite THERE is a popup panel / loading overlay, not the menu backdrop:
        // hiding it left the news popup, the create-game panel and the account loading screen see-through.
        private static readonly string[] BackdropSkipSegments =
        {
            "/Announcement/", "/StatsPopup/", "/PrivacyPolicy/", "/AdPolicy/", "/ControllerDisconnectScreen/", "/CreateGameScreen/",
            "/CreditsSizer/", "/AdsMenu/", "/RightPanel/", "/LeftPanel/"
        };

        // objects switched off by name / as particles: the keeper switches them off again if the game turns them back on
        private static readonly List<GameObject> hiddenObjects = new List<GameObject>();

        private static bool IsMenuRootPath(string path)
        {
            return path.StartsWith("MainMenuManager/", StringComparison.Ordinal);
        }

        private static bool InSkippedPopup(string path)
        {
            foreach (string segment in BackdropSkipSegments)
            {
                if (path.IndexOf(segment, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static void HideVanillaBackdrops(Scene scene, Camera cam)
        {
            float viewHeight = cam.orthographic ? cam.orthographicSize * 2f : 6f;
            float viewWidth = viewHeight * cam.aspect;
            int hiddenNow = 0;

            // 1) names from the cfg (exact, case-insensitive). Only objects of the main menu itself that are switched on right now.
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string raw = FACMainMenuCustomizer.ResolveList(FACMainMenuCustomizer.HideBackdropObjects, FACMainMenuCustomizer.DefaultBackdropNames, FACMainMenuCustomizer.OldDefaultBackdropNames);
            foreach (string part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                if (name.Length > 0) names.Add(name);
            }

            if (names.Count > 0)
            {
                foreach (GameObject go in SceneGameObjects(scene))
                {
                    try
                    {
                        if (go == null || !go.activeSelf || go == backgroundObject || !names.Contains(go.name)) continue;

                        string path = GetPath(go.transform);
                        if (!IsMenuRootPath(path) || InSkippedPopup(path)) continue;

                        go.SetActive(false);
                        hiddenObjects.Add(go);
                        hiddenNow++;
                        System.Console.WriteLine(Tag + "switched off vanilla object " + path);
                    }
                    catch { }
                }
            }

            // 2) any VISIBLE sprite of the menu that covers (almost) the whole view is a backdrop
            foreach (SpriteRenderer sprite in SceneComponents<SpriteRenderer>(scene))
            {
                try
                {
                    if (sprite == null || !sprite.enabled || sprite.sprite == null || sprite.gameObject == backgroundObject) continue;
                    if (!sprite.gameObject.activeInHierarchy) continue; // popups are switched off right now: leave them alone

                    int id = sprite.GetInstanceID();
                    if (hiddenIds.Contains(id)) continue;
                    if (sprite.color.a < 0.9f || LooksLikeOverlay(sprite.gameObject.name)) continue;

                    Vector3 size = sprite.bounds.size;
                    if (size.x < viewWidth * 0.85f || size.y < viewHeight * 0.85f) continue;

                    string path = GetPath(sprite.transform);
                    if (!IsMenuRootPath(path) || InSkippedPopup(path)) continue;

                    sprite.enabled = false;
                    hiddenIds.Add(id);
                    hiddenList.Add(sprite);
                    hiddenNow++;
                    System.Console.WriteLine(Tag + $"hid full-screen sprite {path} ({size.x:0.#}x{size.y:0.#}, order {sprite.sortingOrder})");
                }
                catch { }
            }

            // 3) the floating crewmates (a dump of the 19.0.0 menu showed a dozen PlayerParticle clones under EjectButtonMenu that no name rule caught)
            hiddenNow += HideMenuParticles(scene);

            if (hiddenNow > 0) System.Console.WriteLine(Tag + $"{hiddenNow} vanilla backdrop object(s) hidden.");
        }

        // Switches off the PlayerParticle clones, or their spawner when its name says so (a clone's parent keeps making new ones).
        private static int HideMenuParticles(Scene scene)
        {
            int count = 0;
            foreach (SpriteRenderer sprite in SceneComponents<SpriteRenderer>(scene))
            {
                try
                {
                    if (sprite == null || !sprite.gameObject.activeInHierarchy) continue;
                    if (sprite.gameObject.name.IndexOf("PlayerParticle", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    string path = GetPath(sprite.transform);
                    if (!IsMenuRootPath(path)) continue;

                    GameObject target = sprite.gameObject;
                    Transform? parent = target.transform.parent;
                    if (parent != null &&
                        (parent.name.IndexOf("Eject", StringComparison.OrdinalIgnoreCase) >= 0 || parent.name.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        target = parent.gameObject;
                    }

                    target.SetActive(false);
                    hiddenObjects.Add(target);
                    count++;
                    if (count <= 3) System.Console.WriteLine(Tag + "switched off menu particles at " + GetPath(target.transform));
                }
                catch { }
            }
            return count;
        }

        private static int PickLayer(global::MainMenuManager host, Camera cam)
        {
            int layer = 0;
            try { layer = host.gameObject.layer; } catch { }
            if ((cam.cullingMask & (1 << layer)) != 0) return layer;
            for (int i = 0; i < 32; i++)
            {
                if ((cam.cullingMask & (1 << i)) != 0) return i;
            }
            return 0;
        }

        private static void EnsureBackgroundObject(global::MainMenuManager host, Texture2D texture, Camera cam)
        {
            if (backgroundObject == null || backgroundRenderer == null)
            {
                backgroundObject = new GameObject("FAC_MenuBackground");
                backgroundObject.layer = PickLayer(host, cam);
                backgroundRenderer = backgroundObject.AddComponent<SpriteRenderer>();
                backgroundRenderer.sortingOrder = BackgroundSortingOrder;
                backgroundRenderer.color = Color.white;
                FACMainMenuCustomizer.CustomBackgroundObject = backgroundObject;
            }

            if (backgroundSprite == null || backgroundSpriteSource != texture)
            {
                Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect);
                sprite.hideFlags = HideFlags.HideAndDontSave;
                backgroundSprite = sprite;
                backgroundSpriteSource = texture;
            }

            backgroundRenderer.sprite = backgroundSprite;
            FitBackground(cam);

            int id = backgroundObject.GetInstanceID();
            if (keeperObjectId != id)
            {
                keeperObjectId = id;
                FACIl2Cpp.Run(host, CoKeepBackground(host, id));
                System.Console.WriteLine(Tag + $"custom background '{TheFACCloudEngine.ActiveBackgroundName}' shown ({texture.width}x{texture.height}, layer {backgroundObject.layer}).");
            }
        }

        private static void FitBackground(Camera cam)
        {
            if (backgroundObject == null || backgroundSpriteSource == null) return;

            float depth = Mathf.Max(Mathf.Min(50f, cam.farClipPlane - 2f), cam.nearClipPlane + 1f);
            float viewHeight = cam.orthographic ? cam.orthographicSize * 2f : 2f * depth * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float viewWidth = viewHeight * cam.aspect;
            float spriteWidth = backgroundSpriteSource.width / 100f;
            float spriteHeight = backgroundSpriteSource.height / 100f;
            float cover = Mathf.Max(viewWidth / spriteWidth, viewHeight / spriteHeight) * 1.02f;

            Vector3 camPos = cam.transform.position;
            backgroundObject.transform.position = new Vector3(camPos.x, camPos.y, camPos.z + depth);
            backgroundObject.transform.localScale = new Vector3(cover, cover, 1f);
        }

        // keeps the sprite fitted (window resizes) and keeps the vanilla backdrops / floating crewmates off (the game may switch them back on)
        private static IEnumerator CoKeepBackground(global::MainMenuManager host, int objectId)
        {
            float elapsed = 0f;
            float nextParticleSweep = 3f;
            while (backgroundObject != null && backgroundObject.GetInstanceID() == objectId)
            {
                try
                {
                    Scene scene = host.gameObject.scene;
                    Camera? cam = FindMenuCamera(scene);
                    if (cam != null) FitBackground(cam);

                    if (elapsed < 20f)
                    {
                        foreach (SpriteRenderer sprite in hiddenList)
                        {
                            if (sprite != null && sprite.enabled) sprite.enabled = false;
                        }
                    }

                    // cheap list of a few objects: checked for the whole menu session
                    foreach (GameObject hidden in hiddenObjects)
                    {
                        if (hidden != null && hidden.activeSelf) hidden.SetActive(false);
                    }

                    // new particle clones may be spawned by something else than the object we switched off: look again for a minute
                    if (elapsed >= nextParticleSweep && elapsed < 60f)
                    {
                        nextParticleSweep = elapsed + 3f;
                        HideMenuParticles(scene);
                    }
                }
                catch { }

                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
            }
        }

        // ------------------------------------------------------------------ the frame / panel behind the main buttons
        // The grey metal frame and the dark panel behind Play / Inventory / Shop / News / Account / Settings / Quit / Credits are plain sprites of the menu.
        // Only the SpriteRenderer is switched off, never the object: the buttons are its children. A sprite counts as "behind the buttons" when
        //   * it is not part of any button, it is not full-screen (that is the background code's job) and it is not inside a popup, and
        //   * either its area covers the centre of a main button and is larger than that button (POSITION), or its name / its parent's name has one of the cfg
        //     ButtonPanelWords AND it overlaps a main button (NAME).
        // What was hidden (and, the first time, what was near the buttons but kept) is printed as [FAC MenuLook] lines in LogOutput.log, so a frame that was
        // missed can be fixed by adding its name to ButtonPanelWords. Client-only, display only.
        private static readonly string[] PanelButtonMembers = { "playButton", "inventoryButton", "shopButton", "newsButton", "myAccountButton", "settingsButton", "quitButton", "creditsButton" };
        private static readonly string[] PanelSkipSegments = { "/Announcement/", "/StatsPopup/", "/PrivacyPolicy/", "/AdPolicy/", "/ControllerDisconnectScreen/", "/CreateGameScreen/", "/CreditsSizer/", "/AdsMenu/" };

        private static readonly List<SpriteRenderer> panelHidden = new List<SpriteRenderer>();
        private static readonly HashSet<int> panelHiddenIds = new HashSet<int>();
        private static bool panelReported;
        private static int panelKeeperHostId;

        private static string[] PanelWords()
        {
            string raw = FACMainMenuCustomizer.ButtonPanelWords != null ? FACMainMenuCustomizer.ButtonPanelWords.Value : FACMainMenuCustomizer.DefaultPanelWords;
            if (string.IsNullOrWhiteSpace(raw)) raw = FACMainMenuCustomizer.DefaultPanelWords;

            var list = new List<string>();
            foreach (string part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string word = part.Trim().ToLowerInvariant();
                if (word.Length > 0) list.Add(word);
            }
            return list.ToArray();
        }

        private static bool InPanelSkippedPopup(string path)
        {
            foreach (string segment in PanelSkipSegments)
            {
                if (path.IndexOf(segment, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        // the eight buttons of the main menu, read from MainMenuManager's own members (names from the type dump); keyword buttons when none of them exists
        private static List<PassiveButton> CollectPanelButtons(global::MainMenuManager host, Scene scene)
        {
            var result = new List<PassiveButton>();
            var seen = new HashSet<int>();

            foreach (KeyValuePair<string, PassiveButton> pair in ReadButtonMembers(host))
            {
                try
                {
                    bool listed = false;
                    foreach (string member in PanelButtonMembers)
                    {
                        if (string.Equals(member, pair.Key, StringComparison.OrdinalIgnoreCase)) { listed = true; break; }
                    }
                    if (!listed || !pair.Value.gameObject.activeInHierarchy || !seen.Add(pair.Value.GetInstanceID())) continue;
                    result.Add(pair.Value);
                }
                catch { }
            }

            if (result.Count == 0)
            {
                foreach (PassiveButton button in CollectMainButtons(host, scene, out _))
                {
                    try { if (button != null && button.gameObject.activeInHierarchy) result.Add(button); }
                    catch { }
                }
            }
            return result;
        }

        // world bounds of everything a button draws right now
        private static bool TryGetButtonBounds(GameObject root, out Bounds bounds)
        {
            bounds = default;
            bool any = false;

            foreach (SpriteRenderer sprite in FACIl2Cpp.GetChildren<SpriteRenderer>(root, false))
            {
                try
                {
                    if (sprite == null || !sprite.enabled || sprite.sprite == null) continue;

                    if (!any) { bounds = sprite.bounds; any = true; }
                    else bounds.Encapsulate(sprite.bounds);
                }
                catch { }
            }
            return any;
        }

        // every sprite that belongs to some button of the menu: those are never "the panel"
        private static HashSet<int> CollectButtonSpriteIds(Scene scene)
        {
            var ids = new HashSet<int>();
            foreach (PassiveButton button in SceneComponents<PassiveButton>(scene))
            {
                try
                {
                    if (button == null || !button.gameObject.activeInHierarchy) continue;
                    foreach (SpriteRenderer sprite in FACIl2Cpp.GetChildren<SpriteRenderer>(button.gameObject, true))
                    {
                        if (sprite != null) ids.Add(sprite.GetInstanceID());
                    }
                }
                catch { }
            }
            return ids;
        }

        // overlap in X / Y only: the panel and the buttons sit at different depths, so Bounds.Intersects (3D) would miss them
        private static bool OverlapsXY(Bounds a, Bounds b)
        {
            return a.min.x <= b.max.x && a.max.x >= b.min.x && a.min.y <= b.max.y && a.max.y >= b.min.y;
        }

        internal static void RemoveButtonPanel(global::MainMenuManager host)
        {
            try
            {
                if (host == null) return;
                if (FACMainMenuCustomizer.HideButtonPanel != null && !FACMainMenuCustomizer.HideButtonPanel.Value) return;

                Scene scene = host.gameObject.scene;
                Camera? cam = FindMenuCamera(scene);
                if (cam == null) return;

                float viewHeight = cam.orthographic ? cam.orthographicSize * 2f : 6f;
                float viewWidth = viewHeight * cam.aspect;

                var targets = new List<Bounds>();
                var grown = new List<Bounds>();
                var targetNames = new List<string>();
                foreach (PassiveButton button in CollectPanelButtons(host, scene))
                {
                    try
                    {
                        if (!TryGetButtonBounds(button.gameObject, out Bounds buttonBounds)) continue;
                        targets.Add(buttonBounds);
                        targetNames.Add(button.gameObject.name);

                        Bounds wider = buttonBounds;
                        wider.Expand(1f); // a frame often sits just outside the buttons
                        grown.Add(wider);
                    }
                    catch { }
                }
                if (targets.Count == 0) return; // the buttons are not on screen yet: the keeper tries again

                HashSet<int> owned = CollectButtonSpriteIds(scene);
                string[] words = PanelWords();
                List<string>? kept = panelReported ? null : new List<string>();
                int hiddenNow = 0;

                foreach (SpriteRenderer sprite in SceneComponents<SpriteRenderer>(scene))
                {
                    try
                    {
                        if (sprite == null || !sprite.enabled || sprite.sprite == null || !sprite.gameObject.activeInHierarchy) continue;

                        int id = sprite.GetInstanceID();
                        if (owned.Contains(id) || panelHiddenIds.Contains(id) || hiddenIds.Contains(id) || sprite.gameObject == backgroundObject) continue;

                        string objectName = sprite.gameObject.name ?? string.Empty;
                        if (objectName.StartsWith("FAC_", StringComparison.Ordinal)) continue;
                        if (objectName.IndexOf("PlayerParticle", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (sprite.color.a < 0.05f) continue;

                        string path = GetPath(sprite.transform);
                        if (!IsMenuRootPath(path) || InPanelSkippedPopup(path)) continue;

                        Bounds area = sprite.bounds;
                        Vector3 size = area.size;
                        if (size.x >= viewWidth * 0.85f && size.y >= viewHeight * 0.85f) continue; // a full-screen backdrop: ApplyBackground's job

                        Transform? parent = sprite.transform.parent;
                        string identity = (objectName + " " + (parent != null ? parent.name : string.Empty)).ToLowerInvariant();
                        bool nameMatch = MatchesKeyword(identity, words);
                        bool overlay = LooksLikeOverlay(objectName); // tints / fades / shadows are only ever hidden by name

                        bool byPosition = false, byName = false, nearButton = false;
                        for (int i = 0; i < targets.Count; i++)
                        {
                            if (!OverlapsXY(grown[i], area)) continue;
                            nearButton = true;

                            Bounds target = targets[i];
                            Vector3 center = target.center;
                            bool covers = center.x >= area.min.x && center.x <= area.max.x && center.y >= area.min.y && center.y <= area.max.y;
                            bool larger = size.x >= target.size.x * 1.05f || size.y >= target.size.y * 1.05f;

                            if (covers && larger && !overlay) byPosition = true;
                            if (nameMatch) byName = true;
                        }

                        if (byPosition || byName)
                        {
                            sprite.enabled = false;
                            panelHiddenIds.Add(id);
                            panelHidden.Add(sprite);
                            hiddenNow++;
                            System.Console.WriteLine(Tag + $"hid button panel sprite {path} ({size.x:0.#}x{size.y:0.#}, order {sprite.sortingOrder}, by {(byPosition ? "position" : "name")}).");
                        }
                        else if (kept != null && nearButton && kept.Count < 25)
                        {
                            kept.Add($"{path} ({size.x:0.#}x{size.y:0.#}, order {sprite.sortingOrder})");
                        }
                    }
                    catch { }
                }

                if (!panelReported)
                {
                    panelReported = true;
                    System.Console.WriteLine(Tag + $"button panel: {targets.Count} main button area(s) [{string.Join(", ", targetNames)}], {hiddenNow} sprite(s) hidden."
                        + (kept != null && kept.Count > 0 ? " Near the buttons but kept: " + string.Join(" | ", kept) : string.Empty));
                }
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "removing the button panel failed: " + ex.Message); }
        }

        private static void StartPanelKeeper(global::MainMenuManager host)
        {
            try
            {
                if (host == null) return;

                int id = host.GetInstanceID();
                if (panelKeeperHostId == id) return;

                panelKeeperHostId = id;
                FACIl2Cpp.Run(host, CoKeepPanelHidden(host, id));
            }
            catch { }
        }

        // keeps the hidden sprites off (the game may switch them back on when a sub-menu closes) and looks for late ones during the first 30 s
        private static IEnumerator CoKeepPanelHidden(global::MainMenuManager host, int hostId)
        {
            float elapsed = 0f;
            float nextScan = 2f;
            while (host != null && panelKeeperHostId == hostId)
            {
                try
                {
                    foreach (SpriteRenderer sprite in panelHidden)
                    {
                        if (sprite != null && sprite.enabled) sprite.enabled = false;
                    }

                    if (elapsed >= nextScan && elapsed < 30f)
                    {
                        nextScan = elapsed + 3f;
                        RemoveButtonPanel(host);
                    }
                }
                catch { }

                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
            }
        }

        // ------------------------------------------------------------------ buttons
        // Buttons that must never be resized / tinted even when a keyword matches: navigation, code entry and the account call-to-action tiles
        private static readonly string[] ButtonExcludeWords = { "back", "cta", "code", "field", "create", "close", "popover", "confirm" };

        private static string[] Keywords()
        {
            string raw = FACMainMenuCustomizer.ResolveList(FACMainMenuCustomizer.MenuButtonKeywords, FACMainMenuCustomizer.DefaultButtonKeywords, FACMainMenuCustomizer.OldDefaultButtonKeywords);
            var list = new List<string>();
            foreach (string part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string keyword = part.Trim().ToLowerInvariant();
                if (keyword.Length > 0) list.Add(keyword);
            }
            return list.ToArray();
        }

        private static bool MatchesKeyword(string name, string[] keywords)
        {
            string lower = (name ?? string.Empty).ToLowerInvariant();
            foreach (string keyword in keywords)
            {
                if (lower.Contains(keyword)) return true;
            }
            return false;
        }

        private static bool IsExcludedButton(string memberName, string objectName)
        {
            string lower = ((memberName ?? string.Empty) + " " + (objectName ?? string.Empty)).ToLowerInvariant();
            foreach (string word in ButtonExcludeWords)
            {
                if (lower.Contains(word)) return true;
            }
            return false;
        }

        // every PassiveButton the game itself keeps on MainMenuManager (IL2CPP fields show up as properties, so both are read)
        private static List<KeyValuePair<string, PassiveButton>> ReadButtonMembers(global::MainMenuManager host)
        {
            var found = new List<KeyValuePair<string, PassiveButton>>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type type = host.GetType();

            try
            {
                foreach (PropertyInfo property in type.GetProperties(flags))
                {
                    if (!typeof(PassiveButton).IsAssignableFrom(property.PropertyType) || property.GetIndexParameters().Length > 0) continue;
                    PassiveButton? button = null;
                    try { button = property.GetValue(host, null) as PassiveButton; } catch { }
                    if (button != null) found.Add(new KeyValuePair<string, PassiveButton>(property.Name, button));
                }
            }
            catch { }

            try
            {
                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (!typeof(PassiveButton).IsAssignableFrom(field.FieldType)) continue;
                    PassiveButton? button = null;
                    try { button = field.GetValue(host) as PassiveButton; } catch { }
                    if (button != null) found.Add(new KeyValuePair<string, PassiveButton>(field.Name, button));
                }
            }
            catch { }

            return found;
        }

        private static List<PassiveButton> CollectMainButtons(global::MainMenuManager host, Scene scene, out string how)
        {
            string[] keywords = Keywords();
            var all = new List<PassiveButton>();
            var matched = new List<PassiveButton>();
            var seen = new HashSet<int>();

            foreach (KeyValuePair<string, PassiveButton> pair in ReadButtonMembers(host))
            {
                if (!seen.Add(pair.Value.GetInstanceID())) continue;
                if (IsExcludedButton(pair.Key, pair.Value.gameObject.name)) continue;
                all.Add(pair.Value);
                if (MatchesKeyword(pair.Key, keywords) || MatchesKeyword(pair.Value.gameObject.name, keywords)) matched.Add(pair.Value);
            }

            // keyword match first; if the names don't match anything, the (non-excluded) buttons MainMenuManager holds ARE the main buttons
            List<PassiveButton> result = matched.Count > 0 ? matched : all;
            string source = matched.Count > 0 ? "MainMenuManager members (keyword match)" : "all MainMenuManager button members";

            var have = new HashSet<int>();
            foreach (PassiveButton button in result) have.Add(button.GetInstanceID());

            int fromScene = 0;
            foreach (PassiveButton button in SceneComponents<PassiveButton>(scene))
            {
                try
                {
                    if (!button.gameObject.activeInHierarchy || IsExcludedButton(string.Empty, button.gameObject.name)) continue;
                    if (!IsMenuRootPath(GetPath(button.transform)) || !MatchesKeyword(button.gameObject.name, keywords)) continue;
                    if (have.Add(button.GetInstanceID())) { result.Add(button); fromScene++; }
                }
                catch { }
            }

            how = $"{source}, +{fromScene} from a scene name scan";
            return result;
        }

        internal static void ApplyButtons(global::MainMenuManager host)
        {
            try
            {
                if (FACMainMenuCustomizer.ResizeMenuButtons != null && !FACMainMenuCustomizer.ResizeMenuButtons.Value) return;

                float factor = Mathf.Clamp(FACMainMenuCustomizer.MenuButtonScale != null ? FACMainMenuCustomizer.MenuButtonScale.Value : 1f, 0.3f, 2f);
                bool tint = FACMainMenuCustomizer.TintMenuButtons == null || FACMainMenuCustomizer.TintMenuButtons.Value;

                List<PassiveButton> buttons = CollectMainButtons(host, host.gameObject.scene, out string how);
                if (buttons.Count == 0)
                {
                    System.Console.WriteLine(Tag + "no main menu buttons found - see the [FAC MenuDump] button list and put the real names into MenuButtonKeywords.");
                    return;
                }

                int changed = 0;
                var names = new List<string>();
                foreach (PassiveButton button in buttons)
                {
                    try
                    {
                        Transform t = button.transform;
                        int id = button.GetInstanceID();
                        if (!originalScales.TryGetValue(id, out Vector3 original))
                        {
                            original = t.localScale;
                            originalScales[id] = original;
                        }

                        Vector3 target = original * factor;
                        if ((t.localScale - target).sqrMagnitude > 0.000001f)
                        {
                            t.localScale = target;
                            changed++;
                        }
                        if (tint) StyleButton(button);
                        names.Add(button.gameObject.name);
                    }
                    catch { }
                }

                if (changed > 0) System.Console.WriteLine(Tag + $"{changed} main menu button(s) resized to x{factor:0.##} via {how}: {string.Join(", ", names)}");
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "button resize failed: " + ex.Message); }
        }

        private static void StyleButton(PassiveButton button)
        {
            var inactive = new Color(0.54f, 0.17f, 0.89f, 1f);
            var active = new Color(0.66f, 0.3f, 1f, 1f);
            try { button.inactiveSprites.GetComponent<SpriteRenderer>().color = inactive; } catch { }
            try { button.activeSprites.GetComponent<SpriteRenderer>().color = active; } catch { }
            try { var sprite = button.GetComponent<SpriteRenderer>(); if (sprite != null) sprite.color = inactive; } catch { }
            try { var image = button.GetComponent<Image>(); if (image != null) image.color = inactive; } catch { }
        }

        // ------------------------------------------------------------------ diagnostics ([FAC MenuDump] lines in LogOutput.log)
        private static void DumpHierarchy(global::MainMenuManager host)
        {
            try
            {
                Scene scene = host.gameObject.scene;
                Camera? cam = FindMenuCamera(scene);
                float viewHeight = 6f, viewWidth = 10.6f;
                const string p = "[FAC MenuDump] ";

                if (cam != null)
                {
                    if (cam.orthographic) viewHeight = cam.orthographicSize * 2f;
                    viewWidth = viewHeight * cam.aspect;
                    System.Console.WriteLine(p + $"camera {GetPath(cam.transform)} ortho={cam.orthographic} size={cam.orthographicSize:0.##} aspect={cam.aspect:0.##} mask={cam.cullingMask} near={cam.nearClipPlane:0.#} far={cam.farClipPlane:0.#}");
                }
                else System.Console.WriteLine(p + "no camera found");

                int count = 0;
                foreach (KeyValuePair<string, PassiveButton> pair in ReadButtonMembers(host))
                {
                    if (count++ >= 40) break;
                    System.Console.WriteLine(p + $"MainMenuManager member '{pair.Key}' -> {GetPath(pair.Value.transform)} scale={pair.Value.transform.localScale.x:0.##}");
                }

                // only what is VISIBLE right now: the first dump listed 80 inactive popup buttons and hid the few things that mattered
                count = 0;
                foreach (PassiveButton button in SceneComponents<PassiveButton>(scene))
                {
                    try
                    {
                        if (!button.gameObject.activeInHierarchy) continue;
                        if (count++ >= 60) break;
                        string label = string.Empty;
                        foreach (TMP_Text text in FACIl2Cpp.GetChildren<TMP_Text>(button, true))
                        {
                            if (text != null && !string.IsNullOrWhiteSpace(text.text)) { label = text.text.Trim(); break; }
                        }
                        if (label.Length > 40) label = label.Substring(0, 40);
                        System.Console.WriteLine(p + $"button {GetPath(button.transform)} scale={button.transform.localScale.x:0.##} label='{label}'");
                    }
                    catch { }
                }

                count = 0;
                foreach (SpriteRenderer sprite in SceneComponents<SpriteRenderer>(scene))
                {
                    try
                    {
                        if (sprite.sprite == null || !sprite.enabled || !sprite.gameObject.activeInHierarchy) continue;
                        Vector3 size = sprite.bounds.size;
                        if (size.x < viewWidth * 0.35f && size.y < viewHeight * 0.35f) continue;
                        if (count++ >= 40) break;
                        System.Console.WriteLine(p + $"visible sprite {GetPath(sprite.transform)} size={size.x:0.#}x{size.y:0.#} order={sprite.sortingOrder} alpha={sprite.color.a:0.##}");
                    }
                    catch { }
                }

                // anything that looks like a particle effect and is still running
                count = 0;
                foreach (GameObject go in SceneGameObjects(scene))
                {
                    try
                    {
                        if (go == null || !go.activeInHierarchy || go.name.IndexOf("particle", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (go.name.StartsWith("FAC_", StringComparison.Ordinal)) continue;
                        if (count++ >= 15) break;
                        System.Console.WriteLine(p + $"particle-like object {GetPath(go.transform)}");
                    }
                    catch { }
                }

                count = 0;
                foreach (Canvas canvas in SceneComponents<Canvas>(scene))
                {
                    if (count++ >= 20) break;
                    System.Console.WriteLine(p + $"canvas {GetPath(canvas.transform)} mode={canvas.renderMode} order={canvas.sortingOrder}");
                }
            }
            catch (Exception ex) { System.Console.WriteLine(Tag + "menu dump failed: " + ex.Message); }
        }
    }
}
