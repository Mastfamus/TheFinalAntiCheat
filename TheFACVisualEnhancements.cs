#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace AmongUsPCMod
{
  
     // ============================================================================
    // 1. CLICKABLE LOCAL CUSTOM TAGS (Base Presets + Active Map Rooms)
    // ============================================================================
    internal static class FACCustomTags
    {
        internal readonly struct TagPreset
        {
            public readonly string Label;
            public readonly string HexColor;
            public TagPreset(string label, string hexColor) { Label = label; HexColor = hexColor; }
        }

        internal static readonly TagPreset[] BasePresets =
        {
            new TagPreset("Sus", "#FF3333"),
            new TagPreset("Clear", "#00FF66"),
            new TagPreset("Impostor", "#942020e5"),
            new TagPreset("ShapeShifter", "#d60d0d"),
            new TagPreset("Phantom", "#D60d0d"),
            new TagPreset("Viper", "#0bd136e8"),
            new TagPreset("Crewmate", "#8CFFFF"),
            new TagPreset("Engineer", "#22C6CC"),
            new TagPreset("Scientist", "#EC7678"),
            new TagPreset("Tracker", "#EEF11D"),
            new TagPreset("Noisemaker", "#FFFBC9"),
            new TagPreset("Detective", "#4B81BE"),
            new TagPreset("Judge", "#6B2FBB"),
            new TagPreset("Influencer", "#71491e"),
            new TagPreset("Guardian", "#8CFFDB"),
        };

        private static readonly Dictionary<byte, TagPreset> ActiveTagBySlot = new();

        internal static List<TagPreset> GetPresetsForCurrentMap()
        {
            var list = new List<TagPreset>(BasePresets);
            var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in BasePresets) seenLabels.Add(p.Label);

            try
            {
                if (global::ShipStatus.Instance != null && global::ShipStatus.Instance.AllRooms != null)
                {
                    var roomNames = new List<string>();
                    foreach (var room in global::ShipStatus.Instance.AllRooms)
                    {
                        if (room == null) continue;
                        SystemTypes sys = room.RoomId;
                        if (sys == SystemTypes.Hallway || sys == SystemTypes.Outside) continue;

                        string roomLabel = TranslationController.Instance != null
                            ? TranslationController.Instance.GetString(sys)
                            : sys.ToString();

                        if (string.IsNullOrWhiteSpace(roomLabel) || roomLabel.StartsWith("STRMISS", StringComparison.OrdinalIgnoreCase))
                            roomLabel = sys.ToString();

                        roomLabel = roomLabel.Trim();
                        if (seenLabels.Add(roomLabel))
                            roomNames.Add(roomLabel);
                    }

                    roomNames.Sort(StringComparer.OrdinalIgnoreCase);
                    foreach (string name in roomNames)
                    {
                        list.Add(new TagPreset(name, "#B8C7E0"));
                    }
                }
            }
            catch { }

            return list;
        }

        internal static void SetTag(byte playerId, TagPreset preset) => ActiveTagBySlot[playerId] = preset;
        internal static void ClearTag(byte playerId) => ActiveTagBySlot.Remove(playerId);
        internal static void ClearAll() => ActiveTagBySlot.Clear();

        internal static string GetFormattedTag(byte playerId)
        {
            if (!ActiveTagBySlot.TryGetValue(playerId, out var p))
                return string.Empty;
            return $"<color={p.HexColor}>[{p.Label}]</color> ";
        }

        internal static string GetButtonPillText(byte playerId)
        {
            if (!ActiveTagBySlot.TryGetValue(playerId, out var p))
                return "<color=#AAAAAA>[+Tag]</color>";
            return $"<color={p.HexColor}>[{p.Label}]</color>";
        }
    }


    // ============================================================================
    // 2. ROLE REVEAL SCREEN COLORS (YouAreText + Bean Aura + BackgroundBar)
    // ============================================================================
    [HarmonyPatch(typeof(global::IntroCutscene))]
    internal static class FACIntroRoleColorPatch
    {
        private static void ApplyRoleRevealColors(global::IntroCutscene cutscene)
        {
            try
            {
                var local = global::PlayerControl.LocalPlayer;
                if (cutscene == null || local == null || local.Data == null || local.Data.Role == null) return;

                RoleTypes role = local.Data.Role.Role;
                Color roleColor = RoleHelper.GetRoleColor(role);

                if (cutscene.YouAreText != null)
                    cutscene.YouAreText.color = roleColor;

                if (cutscene.RoleText != null)
                    cutscene.RoleText.color = roleColor;

                if (cutscene.RoleBlurbText != null)
                    cutscene.RoleBlurbText.color = Color.Lerp(roleColor, Color.white, 0.35f);

                if (cutscene.BackgroundBar != null && cutscene.BackgroundBar.material != null)
                    cutscene.BackgroundBar.material.color = roleColor;

                if (cutscene.Foreground != null && cutscene.Foreground.material != null)
                    cutscene.Foreground.material.color = roleColor;

                if (cutscene.TeamTitle != null && !local.Data.Role.IsImpostor && role != RoleTypes.Crewmate)
                    cutscene.TeamTitle.color = roleColor;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC IntroColor]: {ex.Message}");
            }
        }

        [HarmonyPatch(nameof(global::IntroCutscene.BeginCrewmate))]
        [HarmonyPostfix]
        public static void BeginCrewmate_Postfix(global::IntroCutscene __instance) => ApplyRoleRevealColors(__instance);

        [HarmonyPatch(nameof(global::IntroCutscene.BeginImpostor))]
        [HarmonyPostfix]
        public static void BeginImpostor_Postfix(global::IntroCutscene __instance) => ApplyRoleRevealColors(__instance);

        [HarmonyPatch(nameof(global::IntroCutscene.ShowRole))]
        [HarmonyPostfix]
        public static void ShowRole_Postfix(global::IntroCutscene __instance) => ApplyRoleRevealColors(__instance);
    }

         // ============================================================================
    // 3. MEETING HUD: CLICKABLE TAG PILLS + POPUP PRESET MENU + HOST BANNER
    // ============================================================================
    [HarmonyPatch(typeof(global::MeetingHud))]
    internal static class FACMeetingVisualsPatch
    {
        private static float nextMeetingRefresh;
        private static GameObject? hostBannerRoot;
        private static GameObject? tagMenuRoot;
        private static byte activeTagMenuSlot = byte.MaxValue;
        private static Sprite? solidWhiteSprite;

               private static Sprite GetSolidSprite()
        {
            if (solidWhiteSprite != null) return solidWhiteSprite;

            Texture2D tex = Texture2D.whiteTexture;
            if (tex == null)
            {
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.SetPixel(0, 0, Color.white);
                tex.SetPixel(1, 0, Color.white);
                tex.SetPixel(0, 1, Color.white);
                tex.SetPixel(1, 1, Color.white);
                tex.Apply();
            }

            solidWhiteSprite = FACIl2Cpp.CreateSprite(tex, 1f);
            return solidWhiteSprite!;
        }


        internal static void CloseTagMenu()
        {
            if (tagMenuRoot != null)
            {
                UnityEngine.Object.Destroy(tagMenuRoot);
                tagMenuRoot = null;
            }
            activeTagMenuSlot = byte.MaxValue;
        }

                internal static void ToggleTagMenu(global::MeetingHud meeting, PlayerVoteArea pva, byte slotId, TextMeshPro pillTmp)
        {
            if (tagMenuRoot != null && activeTagMenuSlot == slotId)
            {
                CloseTagMenu();
                return;
            }

            CloseTagMenu();
            if (meeting == null || pva == null) return;

            Transform? cancelBtn = pva.Buttons != null ? pva.Buttons.transform.Find("CancelButton") : null;
            if (cancelBtn == null) return;

            activeTagMenuSlot = slotId;
            Transform parent = meeting.meetingContents != null ? meeting.meetingContents : meeting.transform;

            var presets = FACCustomTags.GetPresetsForCurrentMap();

            tagMenuRoot = new GameObject("FAC_TagPresetPopup");
            tagMenuRoot.transform.SetParent(parent, false);
            tagMenuRoot.transform.localPosition = new Vector3(0f, 0f, -45f);

            int cols = 4;
            int totalPresets = presets.Count;
            int presetRows = Mathf.CeilToInt(totalPresets / (float)cols);
            int totalRows = presetRows + 1;

            float cellW = 1.46f;
            float cellH = 0.34f;
            float padX = 0.22f;
            float padTop = 0.42f;
            float padBottom = 0.18f;

            float panelW = cols * cellW + padX * 2f;
            float panelH = totalRows * cellH + padTop + padBottom;

            var bgObj = new GameObject("FAC_PopupBg");
            bgObj.transform.SetParent(tagMenuRoot.transform, false);
            bgObj.transform.localPosition = Vector3.zero;
            bgObj.transform.localScale = new Vector3(panelW, panelH, 1f);
            var bgSr = bgObj.AddComponent<SpriteRenderer>();
            bgSr.sprite = GetSolidSprite();
            bgSr.color = new Color(0.07f, 0.08f, 0.12f, 0.96f);
            var bgCol = bgObj.AddComponent<BoxCollider2D>();
            bgCol.size = Vector2.one;

            var borderObj = new GameObject("FAC_PopupBorder");
            borderObj.transform.SetParent(tagMenuRoot.transform, false);
            borderObj.transform.localPosition = new Vector3(0f, 0f, 0.1f);
            borderObj.transform.localScale = new Vector3(panelW + 0.06f, panelH + 0.06f, 1f);
            var borderSr = borderObj.AddComponent<SpriteRenderer>();
            borderSr.sprite = GetSolidSprite();
            borderSr.color = new Color(0.24f, 0.62f, 1f, 0.85f);

            var headerTmp = UnityEngine.Object.Instantiate(pva.NameText, tagMenuRoot.transform);
            headerTmp.gameObject.name = "FAC_PopupTitle";
            headerTmp.transform.localPosition = new Vector3(0f, panelH * 0.5f - 0.21f, -1f);
            headerTmp.transform.localScale = Vector3.one;
            headerTmp.alignment = TextAlignmentOptions.Center;
            headerTmp.fontSize = 1.85f;
            headerTmp.enableWordWrapping = false;

            PlayerControl? targetPc = FACHostActions.FindPlayerBySlot(slotId);
            string targetName = targetPc != null && targetPc.Data != null ? targetPc.Data.PlayerName : $"Player {slotId}";
            headerTmp.text = $"<color=#8CFFFF><b>Select Tag:</b></color> {targetName}";

            float startX = -((cols - 1) * cellW) * 0.5f;
            float startY = panelH * 0.5f - padTop - cellH * 0.5f;

            void ApplySelection(FACCustomTags.TagPreset? selected)
            {
                if (selected.HasValue)
                    FACCustomTags.SetTag(slotId, selected.Value);
                else
                    FACCustomTags.ClearTag(slotId);

                if (pillTmp != null) pillTmp.text = FACCustomTags.GetButtonPillText(slotId);
                if (global::MeetingHud.Instance != null)
                    RefreshMeetingPlayerCards(global::MeetingHud.Instance);
                NameplateInfoPatch.RefreshAllNameplates();
                CloseTagMenu();
            }

            void CreateMenuButton(string btnName, string label, Vector3 localPos, float widthScale, Color bgColor, Action onClick)
            {
                if (tagMenuRoot == null) return;
                GameObject itemObj = UnityEngine.Object.Instantiate(cancelBtn.gameObject, tagMenuRoot.transform);

                itemObj.name = btnName;
                itemObj.SetActive(true);
                itemObj.transform.localPosition = localPos;
                itemObj.transform.localScale = new Vector3(0.60f * widthScale, 0.42f, 1f);

                var sr = itemObj.GetComponent<SpriteRenderer>();
                if (sr != null) sr.color = bgColor;

                var col = itemObj.GetComponent<BoxCollider2D>();
                if (col == null) col = itemObj.AddComponent<BoxCollider2D>();
                col.enabled = true;
                col.isTrigger = true;
                col.size = new Vector2(2.15f, 0.72f);
                col.offset = Vector2.zero;

                Transform highlight = itemObj.transform.Find("ControllerHighlight");
                if (highlight != null)
                {
                    var hSr = highlight.GetComponent<SpriteRenderer>();
                    if (hSr != null) hSr.color = new Color(0.25f, 0.85f, 1f, 0.75f);
                }

                TextMeshPro itemTmp = UnityEngine.Object.Instantiate(pva.NameText, itemObj.transform);
                itemTmp.gameObject.name = btnName + "_Text";
                itemTmp.transform.localPosition = new Vector3(0f, 0f, -1f);
                itemTmp.transform.localScale = new Vector3(1.45f / widthScale, 2.0f, 1f);
                itemTmp.alignment = TextAlignmentOptions.Center;
                itemTmp.fontSize = 1.50f;
                itemTmp.enableWordWrapping = false;
                itemTmp.text = label;

                var passive = itemObj.GetComponent<PassiveButton>();
                if (passive != null)
                {
                    passive.enabled = true;
                    passive.SetButtonEnableState(true);
                    FACIl2Cpp.SetClick(passive, onClick);
                }
            }

            for (int i = 0; i < totalPresets; i++)
            {
                var preset = presets[i];
                int row = i / cols;
                int colIdx = i % cols;

                Vector3 pos = new Vector3(startX + colIdx * cellW, startY - row * cellH, -2f);
                CreateMenuButton(
                    $"FAC_TagOption_{preset.Label}",
                    $"<color={preset.HexColor}><b>{preset.Label}</b></color>",
                    pos,
                    1.0f,
                    new Color(0.14f, 0.16f, 0.23f, 0.95f),
                    () => ApplySelection(preset)
                );
            }

            float bottomY = startY - presetRows * cellH;
            CreateMenuButton(
                "FAC_TagOption_Clear",
                "<color=#FF6666><b>Clear Tag</b></color>",
                new Vector3(-cellW * 0.65f, bottomY, -2f),
                1.0f,
                new Color(0.24f, 0.11f, 0.13f, 0.95f),
                () => ApplySelection(null)
            );

            CreateMenuButton(
                "FAC_TagOption_Close",
                "<color=#CCCCCC><b>Close</b></color>",
                new Vector3(cellW * 0.65f, bottomY, -2f),
                1.0f,
                new Color(0.18f, 0.18f, 0.22f, 0.95f),
                CloseTagMenu
            );
        }


        [HarmonyPatch(nameof(global::MeetingHud.PopulateButtons))]
        [HarmonyPostfix]
        public static void PopulateButtons_Postfix(global::MeetingHud __instance)
        {
            try
            {
                if (__instance == null || __instance.playerStates == null) return;

                for (int i = 0; i < __instance.playerStates.Length; i++)
                {
                    PlayerVoteArea pva = __instance.playerStates[i];
                    if (pva == null) continue;

                    AttachTagButtonToCard(pva, pva.PlayerId);
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC MeetingPopulate]: {ex.Message}");
            }
        }

        [HarmonyPatch(nameof(global::MeetingHud.Start))]
        [HarmonyPostfix]
        public static void Start_Postfix(global::MeetingHud __instance)
        {
            nextMeetingRefresh = 0f;
            CloseTagMenu();
            CreateTopLeftHostBanner(__instance);
            RefreshMeetingPlayerCards(__instance);
        }

               [HarmonyPatch(nameof(global::MeetingHud.Update))]
        [HarmonyPostfix]
        public static void Update_Postfix(global::MeetingHud __instance)
        {
            if (__instance == null) return;
            float now = Time.unscaledTime;
            if (now < nextMeetingRefresh) return;
            nextMeetingRefresh = now + 0.5f;

            RefreshMeetingPlayerCards(__instance);
        }

        [HarmonyPatch(nameof(global::MeetingHud.OnDestroy))]
        [HarmonyPostfix]
        public static void OnDestroy_Postfix()
        {
            CloseTagMenu();
            if (hostBannerRoot != null)
            {
                UnityEngine.Object.Destroy(hostBannerRoot);
                hostBannerRoot = null;
            }
        }

        internal static void AttachTagButtonToCard(PlayerVoteArea pva, byte slotId)
        {
            try
            {
                var local = global::PlayerControl.LocalPlayer;
                if (pva == null || pva.Buttons == null || pva.NameText == null || local == null || local.Data == null) return;
                if (slotId == local.PlayerId || slotId == byte.MaxValue) return;

                if (pva.transform.Find("FAC_TagPillButton") != null) return;

                Transform cancelBtn = pva.Buttons.transform.Find("CancelButton");
                if (cancelBtn == null) return;

                GameObject tagBtnObj = UnityEngine.Object.Instantiate(cancelBtn.gameObject, pva.transform);
                tagBtnObj.name = "FAC_TagPillButton";
                tagBtnObj.SetActive(true);
                tagBtnObj.transform.localPosition = new Vector3(-0.92f, -0.16f, -5f);
                tagBtnObj.transform.localScale = new Vector3(0.55f, 0.42f, 1f);

                var sr = tagBtnObj.GetComponent<SpriteRenderer>();
                if (sr != null) sr.color = new Color(0.12f, 0.12f, 0.18f, 0.85f);

                var col = tagBtnObj.GetComponent<BoxCollider2D>();
                if (col == null) col = tagBtnObj.AddComponent<BoxCollider2D>();
                col.enabled = true;
                col.isTrigger = true;
                col.size = new Vector2(1.25f, 0.75f);
                col.offset = Vector2.zero;

                Transform highlight = tagBtnObj.transform.Find("ControllerHighlight");
                if (highlight != null)
                {
                    var hSr = highlight.GetComponent<SpriteRenderer>();
                    if (hSr != null) hSr.color = new Color(0f, 1f, 1f, 0.7f);
                }

                TextMeshPro pillTmp = UnityEngine.Object.Instantiate(pva.NameText, tagBtnObj.transform);
                pillTmp.gameObject.name = "FAC_TagPillText";
                pillTmp.transform.localPosition = new Vector3(0f, 0f, -1f);
                pillTmp.transform.localScale = new Vector3(1.6f, 2.0f, 1f);
                pillTmp.alignment = TextAlignmentOptions.Center;
                pillTmp.fontSize = 1.65f;
                pillTmp.enableWordWrapping = false;
                pillTmp.text = FACCustomTags.GetButtonPillText(slotId);

                var passiveBtn = tagBtnObj.GetComponent<PassiveButton>();
                if (passiveBtn != null)
                {
                    passiveBtn.enabled = true;
                    passiveBtn.SetButtonEnableState(true);
                    FACIl2Cpp.SetClick(passiveBtn, () =>
                    {
                        if (global::MeetingHud.Instance != null)
                            ToggleTagMenu(global::MeetingHud.Instance, pva, slotId, pillTmp);
                    });
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC MeetingTagButton]: {ex.Message}");
            }
        }

        private static void CreateTopLeftHostBanner(global::MeetingHud meeting)
        {
            try
            {
                if (hostBannerRoot != null)
                {
                    UnityEngine.Object.Destroy(hostBannerRoot);
                    hostBannerRoot = null;
                }

                var client = AmongUsClient.Instance;
                var hostClient = client != null ? client.GetHost() : null;
                var hostInfo = hostClient != null && hostClient.Character != null
                    ? hostClient.Character.Data
                    : (GameData.Instance != null ? GameData.Instance.GetHost() : null);

                if (hostInfo == null) return;

                Transform parent = meeting.meetingContents != null ? meeting.meetingContents : meeting.transform;
                hostBannerRoot = new GameObject("FAC_MeetingHostBanner");
                hostBannerRoot.transform.SetParent(parent, false);
                hostBannerRoot.transform.localPosition = new Vector3(-3.85f, 2.38f, -15f);

                PoolablePlayer? templateBean = null;
                TextMeshPro? templateText = null;
                if (meeting.playerStates != null && meeting.playerStates.Length > 0 && meeting.playerStates[0] != null)
                {
                    templateBean = meeting.playerStates[0].PlayerIcon;
                    templateText = meeting.playerStates[0].NameText;
                }

                if (templateBean != null)
                {
                    PoolablePlayer bigBean = UnityEngine.Object.Instantiate(templateBean, hostBannerRoot.transform);
                    bigBean.gameObject.name = "FAC_HostBean";
                    bigBean.transform.localPosition = new Vector3(0.36f, -0.04f, -1f);
                    bigBean.transform.localScale = new Vector3(0.36f, 0.36f, 1f);
                    bigBean.UpdateFromPlayerData(hostInfo, PlayerOutfitType.Default, PlayerMaterial.MaskType.None, false, null, false);
                }

                if (templateText != null)
                {
                    TextMeshPro hostLabel = UnityEngine.Object.Instantiate(templateText, hostBannerRoot.transform);
                    hostLabel.gameObject.name = "FAC_HostLabel";
                    hostLabel.transform.localPosition = new Vector3(-0.35f, 0.02f, -1f);
                    hostLabel.alignment = TextAlignmentOptions.Left;
                    hostLabel.fontSize = 2.0f;
                    hostLabel.enableWordWrapping = false;

                    string hostName = (hostInfo.PlayerName ?? "Host").RemoveHtmlTags().Trim();
                    hostLabel.text = $"<color=#FFD700><b>Host:</b></color>\n<size=85%>{hostName}</size>";
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC MeetingHostBanner]: {ex.Message}");
            }
        }

        internal static void RefreshMeetingPlayerCards(global::MeetingHud meeting)
        {
            try
            {
                if (meeting.playerStates == null) return;
                var local = global::PlayerControl.LocalPlayer;
                if (local == null || local.Data == null) return;

                FACTacticalConfig.Ensure();

                for (int i = 0; i < meeting.playerStates.Length; i++)
                {
                    PlayerVoteArea pva = meeting.playerStates[i];
                    if (pva == null || pva.NameText == null) continue;

                    PlayerControl? pc = FACHostActions.FindPlayerBySlot(pva.PlayerId);
                    if (pc == null || pc.Data == null) continue;

                    if (global::ShipStatus.Instance != null) FACMatchStats.Observe(pc);

                    string rawName = !string.IsNullOrWhiteSpace(pc.Data.PlayerName) ? pc.Data.PlayerName : pc.name;
                    string customTag = FACCustomTags.GetFormattedTag(pc.PlayerId);
                    string staffTag = FACAdminTagsMatrix.GetLocalStaffTag(pc);
                    string radarTag = TheFACRpcRadar.GetNameplateTag(pc.PlayerId);
                    string roleLine = string.Empty;
                    bool isMe = pc.AmOwner;
                    bool impPartner = !isMe && local.Data.Role != null && pc.Data.Role != null && local.Data.Role.IsImpostor && pc.Data.Role.IsImpostor;
                    bool isDead = local.Data.IsDead;

                    if ((isMe || impPartner || isDead) && pc.Data.Role != null)
                    {
                        RoleTypes role = FACMatchStats.RoleToShow(pc);
                        string roleText = $"<color={RoleHelper.GetRoleColorCode(role)}>[{RoleHelper.GetRoleName(role)}]";
                        string counter = FACTacticalConfig.On(FACTacticalConfig.ShowCounters) ? FACMatchStats.BuildCounter(pc, role) : string.Empty;
                        roleLine = counter.Length > 0 ? $"{roleText} {counter}\n" : $"{roleText}\n";
                    }

                    var clientData = FACPlayerLookup.FindClient(pc);
                    string platform = clientData?.PlatformData != null ? clientData.PlatformData.Platform.ToString().Replace("Standalone", "") : "PC";
                    int level = NameplateInfoPatch.GetPlayerLevel(pc);
                    string subLine = $"\n<size=68%><color=#8A2BE2>ID:{pc.PlayerId} Lv.{level} <color=#3D9EFF>[{platform}]";
                    string formatted = $"{roleLine}{customTag}{staffTag}{radarTag}{rawName}{subLine}";
                    if (pva.NameText.text != formatted)
                    {
                        pva.NameText.enableWordWrapping = false;
                        pva.NameText.text = formatted;
                    }
                }
            }
            catch { }
        }
    }


      // ============================================================================
    // 4. CUSTOM REGIONS + SERVER DROPDOWN MULTI-COLUMN CLEANUP
    // ============================================================================
    [HarmonyPatch(typeof(global::ServerManager), nameof(global::ServerManager.LoadServers))]
    internal static class FACCustomRegionsPatch
    {
        private static bool _regionsInjected;

        [HarmonyPostfix]
        public static void LoadServers_Postfix(global::ServerManager __instance)
        {
            if (_regionsInjected || __instance == null) return;
            _regionsInjected = true;

            try
            {
                // One host per region. The game asks this SAME host for the lobby list, the lobby codes and the auth token
                // ("matchmaker" URL), and pings it too. Vanilla does the same (matchmaker-eu.among.us is both Ip and PingServer),
                // so a bare parent domain such as duikbo.at answers 404 / 401 instead of the real matchmaker on au-eu.duikbo.at.
                (string name, string host, ushort port)[] customRegions =
                {
                    ("Modded EU (MEU)", "au-eu.duikbo.at", 443),
                    ("Modded NA (MNA)", "aumods.org", 443),
                    ("Modded Asia (MAS)", "au-as.duikbo.at", 443),
                    ("Niko233 (EU)", "au-eu.niko233.top", 443),
                    ("Niko233 (NA)", "au-us.niko233.top", 443),
                    ("Niko233 (AS)", "au-as.niko233.top", 443),
                    ("Lotus_lobbylist", "lobbies.lotusau.top", 443),   
                    ("AOU Europe", "eu.allofus.dev", 443),
                    ("GG HU", "play-hu.gurge44.eu", 443),               
               //   ("GG US", "play-us.gurge44.eu", 443),               GG US gives an error (Bad Gateway) so it's better off to disable it. Either way there is no need for it.
                };

                // The game saves every region it is given to regionInfo.json. Skipping names that already exist (the old code) meant a
                // wrong address saved by an earlier build was never replaced, so every region is passed to AddOrUpdateRegion, which
                // replaces the entry with the same name.
                foreach (var (name, host, port) in customRegions)
                {
                    var serverInfo = new ServerInfo("Http-1", "https://" + host, port, false);
                    var regionInfo = new StaticHttpRegionInfo(
                        name,
                        StringNames.NoTranslation,
                        host,
                        new Il2CppReferenceArray<ServerInfo>(new[] { serverInfo })
                    );
                    __instance.AddOrUpdateRegion(regionInfo.Cast<IRegionInfo>());
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine($"[FAC CustomRegions]: {ex.Message}");
            }
        }
    }

    internal static class FACCustomServerHelper
    {
        internal static bool IsCustomRegion()
        {
            if (ServerManager.Instance == null || ServerManager.Instance.CurrentRegion == null) return false;
            string name = ServerManager.Instance.CurrentRegion.Name;
            return !string.Equals(name, "North America", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "Europe", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "Asia", StringComparison.OrdinalIgnoreCase);
        }
    }

    // Disable DTLS for custom Impostor servers so joining listed/public games succeeds
    [HarmonyPatch(typeof(InnerNet.InnerNetClient), nameof(InnerNet.InnerNetClient.GetConnectionData))]
    internal static class FACStandaloneDisableDtlsPatch
    {
        [HarmonyPrefix]
        public static void Prefix(ref bool useDtlsLayout)
        {
            if (FACCustomServerHelper.IsCustomRegion())
            {
                useDtlsLayout = false;
            }
        }
    }
    
[HarmonyPatch(typeof(global::ServerDropdown))]
internal static class FACServerDropdownCleanupPatch
{
    [HarmonyPatch(nameof(global::ServerDropdown.FillServerOptions))]
    [HarmonyPrefix]
    public static bool FillServerOptions_Prefix(global::ServerDropdown __instance)
    {
        if (__instance == null || ServerManager.Instance == null || TranslationController.Instance == null)
            return true;

        try
        {
            bool isFindAGame = SceneManager.GetActiveScene().name == "FindAGame";
            int maxPerColumn = isFindAGame ? 7 : 6;
            float columnWidth = isFindAGame ? 4.1f : 4.0f;
            float buttonSpacing = isFindAGame ? 0.52f : 0.5f;

            __instance.ButtonPool.ReclaimAll();
            __instance.controllerSelectable.Clear();

            var rawRegions = ServerManager.Instance.AvailableRegions;
            if (rawRegions == null || rawRegions.Length == 0) return true;

            string currentName = ServerManager.Instance.CurrentRegion != null
                ? ServerManager.Instance.CurrentRegion.Name
                : string.Empty;

            var otherRegions = new List<IRegionInfo>(rawRegions.Length);
            for (int i = 0; i < rawRegions.Length; i++)
            {
                var r = rawRegions[i];
                if (r == null) continue;

                if (r.Name == currentName)
                {
                    __instance.defaultButtonSelected = __instance.firstOption;
                    __instance.firstOption.ChangeButtonText(
                        TranslationController.Instance.GetStringWithDefault(
                            r.TranslateName,
                            r.Name,
                            new Il2CppReferenceArray<Il2CppSystem.Object>(0)));
                }
                else
                {
                    otherRegions.Add(r);
                }
            }

            int totalColumns = Mathf.Max(1, Mathf.CeilToInt(otherRegions.Count / (float)maxPerColumn));
            int maxRows = Mathf.Min(maxPerColumn, otherRegions.Count);

            // In FindAGame (top-right corner), expand additional columns to the RIGHT (-col)
            // so nothing overflows past the right edge of the screen.
                        // Expand additional columns to the RIGHT (+col) so column 0 stays under firstOption
            // and extra columns open into the center/right of the screen instead of behind the left wall.
            float xDirection = 1f;

            for (int idx = 0; idx < otherRegions.Count; idx++)
            {
                var region = otherRegions[idx];
                int col = idx / maxPerColumn;
                int row = idx % maxPerColumn;

                var btn = __instance.ButtonPool.Get<ServerListButton>();
                float xPos = isFindAGame
                    ? xDirection * col * columnWidth
                    : (col - (totalColumns - 1) / 2f) * columnWidth;
                float yPos = __instance.y_posButton - buttonSpacing * row;

                btn.transform.localPosition = new Vector3(xPos, yPos, -2f);
                btn.transform.localScale = Vector3.one;

                btn.Text.text = TranslationController.Instance.GetStringWithDefault(
                    region.TranslateName,
                    region.Name,
                    new Il2CppReferenceArray<Il2CppSystem.Object>(0));
                btn.Text.ForceMeshUpdate();
                FACIl2Cpp.SetClick(btn.Button, () => __instance.ChooseOption(region));
                __instance.controllerSelectable.Add(btn.Button);
            }

            float baseWidth = 4.6f;
            float backgroundHeight = 1.2f + buttonSpacing * Mathf.Max(0, maxRows - 1);
            float extraWidth = columnWidth * (totalColumns - 1);
            float backgroundWidth = baseWidth + extraWidth;

            // Shift the background center RIGHT by half of extraWidth in FindAGame so its left edge stays aligned with column 0
            float bgCenterX = isFindAGame ? (extraWidth / 2f) : 0f;

            __instance.background.transform.localPosition = new Vector3(
                bgCenterX,
                __instance.initialYPos - (backgroundHeight - 1.2f) / 2f,
                0f);
            __instance.background.size = new Vector2(backgroundWidth, backgroundHeight);

            return false;
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[FAC ServerDropdown]: {ex.Message}");
            return true;
        }
    }
}


        // ============================================================================
    // 5. TASK PROGRESS TRACKER (Role Color + Live Percentage + Comms Masking)
    // ============================================================================
    [HarmonyPatch(typeof(global::ProgressTracker))]
    internal static class FACTaskProgressTrackerPatch
    {
        private static string baseTitleText = "Total Tasks Completed";
        private static readonly int FullColorId = Shader.PropertyToID("_FullColor");
        private static float lastPercentage;

        [HarmonyPatch(nameof(global::ProgressTracker.Start))]
        [HarmonyPostfix]
        public static void Start_Postfix(global::ProgressTracker __instance)
        {
            // Always reset cached percentage at the start of every match
            lastPercentage = 0f;

            try
            {
                var titleTransform = __instance.gameObject.transform.Find("TitleText_TMP");
                if (titleTransform != null)
                {
                    var tmp = titleTransform.GetComponent<TextMeshPro>();
                    if (tmp != null && !string.IsNullOrWhiteSpace(tmp.text))
                    {
                        string raw = tmp.text;
                        int parenIdx = raw.IndexOf(" (", StringComparison.Ordinal);
                        baseTitleText = parenIdx > 0 ? raw.Substring(0, parenIdx).Trim() : raw.Trim();
                        tmp.text = baseTitleText;
                    }
                }
            }
            catch { }
        }

        [HarmonyPatch(nameof(global::ProgressTracker.FixedUpdate))]
        [HarmonyPostfix]
        public static void FixedUpdate_Postfix(global::ProgressTracker __instance)
        {
            try
            {
                if (__instance == null || GameData.Instance == null || global::PlayerControl.LocalPlayer == null) return;
                if (global::ShipStatus.Instance == null || GameState.IsLobby)
                {
                    lastPercentage = 0f;
                    return;
                }

                var data = global::PlayerControl.LocalPlayer.Data;
                if (data == null || data.Role == null) return;

                float percentage = GameData.Instance.TotalTasks > 0
                    ? (GameData.Instance.CompletedTasks / (float)GameData.Instance.TotalTasks) * 100f
                    : 0f;

                var taskBarMode = GameManager.Instance != null && GameManager.Instance.LogicOptions != null
                    ? GameManager.Instance.LogicOptions.GetTaskBarMode()
                    : TaskBarMode.Normal;

                if (taskBarMode == TaskBarMode.Normal ||
                    (taskBarMode == TaskBarMode.MeetingOnly && global::MeetingHud.Instance != null))
                {
                    lastPercentage = percentage;
                }

                if (__instance.TileParent != null && __instance.TileParent.material != null)
                {
                    Color barColor = data.Role.IsImpostor
                        ? Color.Lerp(new Color(0.2f, 0.85f, 0.2f), new Color(0.9f, 0.15f, 0.15f), lastPercentage / 100f)
                        : RoleHelper.GetRoleColor(data.Role.Role);
                    __instance.TileParent.material.SetColor(FullColorId, barColor);
                }

                var titleTransform = __instance.gameObject.transform.Find("TitleText_TMP");
                var tmp = titleTransform != null ? titleTransform.GetComponent<TextMeshPro>() : null;
                if (tmp == null) return;

                tmp.fontStyle = FontStyles.Bold;

                if (data.Role.IsImpostor)
                {
                    tmp.text = $"{baseTitleText} ({lastPercentage:F1}%)";
                    return;
                }

                bool commsActive = false;
                if (global::ShipStatus.Instance.Systems != null &&
                    global::ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Comms, out var commsSys) &&
                    commsSys != null)
                {
                    var hud = commsSys.TryCast<HudOverrideSystemType>();
                    var hq = commsSys.TryCast<HqHudSystemType>();
                    commsActive = (hud != null && hud.IsActive) || (hq != null && hq.IsActive);
                }

                bool allDone = data.Tasks != null && data.Tasks.Count > 0 && data.Tasks.ToArray().All(t => t != null && t.Complete);
                tmp.color = commsActive ? Color.gray : (allDone ? Color.green : Color.yellow);
                tmp.text = commsActive ? $"{baseTitleText} (??.?%)" : $"{baseTitleText} ({lastPercentage:F1}%)";
            }
            catch { }
        }
    }
}            