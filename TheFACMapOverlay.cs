#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC MAP OVERLAY (v2.2.0)
    //
    //  Drawn on the vanilla map (the one the M / map button opens), local display only:
    //    * small PICTURES of the real devices: Admin table, Vitals, cameras / door log / binoculars console,
    //      and sabotage repair panels (Reactor, Seismic, O2, Lights, Comms).
    //    * color-coded VENT GROUPS with connecting lines on the map AND matching tint on in-world vents
    //      (strictly gated behind FACTacticalConfig.MapSystemMarkers).
    //    * live dots for every player, ONLY while the local player is dead.
    // ============================================================================
    [HarmonyPatch]
    internal static class FACMapOverlay
    {
        private static GameObject? container;
        private static readonly Dictionary<byte, SpriteRenderer> PlayerDots = new Dictionary<byte, SpriteRenderer>();
        private static readonly List<GameObject> SystemMarks = new List<GameObject>();
        private static readonly Dictionary<int, Color> VentGroupColors = new Dictionary<int, Color>();
        private static int marksBuiltForShip;
        private static int ventGroupsBuiltForShip;
        private static bool lastMarkersState;
        private static Sprite? dotSprite;

        private static MethodInfo? setColors;
        private static bool setColorsResolved;

        private enum Device { Admin, Vitals, Cameras, DoorLog, Binoculars }

        private static readonly Color[] VentGroupPalette = new Color[]
        {
            new Color(1.00f, 0.25f, 0.25f, 1f), // Red
            new Color(0.20f, 0.90f, 0.30f, 1f), // Green
            new Color(0.25f, 0.60f, 1.00f, 1f), // Blue
            new Color(1.00f, 0.85f, 0.15f, 1f), // Yellow
            new Color(0.95f, 0.30f, 0.90f, 1f), // Magenta
            new Color(0.15f, 0.95f, 0.95f, 1f), // Cyan
            new Color(1.00f, 0.55f, 0.15f, 1f), // Orange
            new Color(0.75f, 0.50f, 1.00f, 1f)  // Purple
        };

        private static Color DeviceColor(Device device)
        {
            switch (device)
            {
                case Device.Admin: return new Color(0f, 0.9f, 1f, 1f);
                case Device.Vitals: return new Color(0.33f, 1f, 0.33f, 1f);
                case Device.Cameras: return new Color(1f, 0.84f, 0f, 1f);
                case Device.DoorLog: return new Color(1f, 0.65f, 0f, 1f);
                default: return new Color(0.7f, 0.5f, 1f, 1f);
            }
        }

        private static readonly Color SabotageColor = new Color(1f, 0.27f, 0.27f, 1f);

        private static readonly Dictionary<string, SystemTypes> SabotageTasks = new Dictionary<string, SystemTypes>
        {
            { "ResetReactor", SystemTypes.Reactor },
            { "ResetSeismic", SystemTypes.Laboratory },
            { "RestoreOxy",   SystemTypes.LifeSupp },
            { "FixLights",    SystemTypes.Electrical },
            { "FixComms",     SystemTypes.Comms }
        };

        private static readonly HashSet<SystemTypes> SabotageRooms = new HashSet<SystemTypes>
        {
            SystemTypes.Reactor, SystemTypes.Laboratory, SystemTypes.LifeSupp, SystemTypes.Electrical, SystemTypes.Comms
        };

        [HarmonyPatch(typeof(global::HudManager), nameof(global::HudManager.Update))]
        [HarmonyPostfix]
        public static void HudManager_Update_Postfix()
        {
            try
            {
                if (ShipStatus.Instance == null) return;

                FACTacticalConfig.Ensure();
                bool markersWanted = FACTacticalConfig.On(FACTacticalConfig.MapSystemMarkers);

                // Keep in-world vent tint synced even before the player opens the map
                EnsureVentGroupsCalculated();
                if (markersWanted != lastMarkersState)
                {
                    lastMarkersState = markersWanted;
                    ApplyInWorldVentTint(markersWanted);
                }

                var map = MapBehaviour.Instance;
                if (map == null || !map.IsOpen || map.HerePoint == null) return;

                Transform? parent = map.HerePoint.transform.parent;
                if (parent == null) return;

                EnsureContainer(parent);
                UpdateSystemMarks(map, markersWanted);
                UpdateGhostDots(map);
            }
            catch { }
        }

        private static void EnsureContainer(Transform parent)
        {
            if (container != null && container.transform.parent == parent) return;

            PlayerDots.Clear();
            SystemMarks.Clear();
            marksBuiltForShip = 0;

            container = new GameObject("FAC_MapOverlay");
            container.layer = parent.gameObject.layer;
            container.transform.SetParent(parent, false);
        }

        private static Vector3 ToMapPosition(Vector3 world, float z)
        {
            var ship = ShipStatus.Instance;
            Vector3 position = world / ship.MapScale;
            position.x *= Mathf.Sign(ship.transform.localScale.x);
            position.z = z;
            return position;
        }

        private static Sprite? GetDotSprite()
        {
            if (dotSprite != null) return dotSprite;
            try
            {
                Texture2D texture = Texture2D.whiteTexture;
                if (texture == null) return null;

                Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), texture.width);
                sprite.hideFlags = HideFlags.HideAndDontSave;
                dotSprite = sprite;
                return sprite;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ BFS vent grouping & in-world tinting
        private static void EnsureVentGroupsCalculated()
        {
            var ship = ShipStatus.Instance;
            if (ship == null || ship.AllVents == null) return;

            int shipId = ship.GetInstanceID();
            if (ventGroupsBuiltForShip == shipId) return;
            ventGroupsBuiltForShip = shipId;

            VentGroupColors.Clear();
            Vent[] allVents = ship.AllVents;
            if (allVents.Length == 0) return;

            var unprocessed = new HashSet<Vent>(allVents.Where(v => v != null));
            int groupIndex = 0;

            while (unprocessed.Count > 0)
            {
                Vent start = unprocessed.First();
                var group = new List<Vent>();
                var queue = new Queue<Vent>();
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    Vent current = queue.Dequeue();
                    if (!unprocessed.Remove(current)) continue;

                    group.Add(current);

                    Vent?[] neighbors = new Vent?[] { current.Left, current.Right, current.Center };
                    foreach (Vent? next in neighbors)
                    {
                        if (next != null && unprocessed.Contains(next))
                            queue.Enqueue(next);
                    }
                }

                group.Sort((a, b) => a.Id.CompareTo(b.Id));
                Color groupColor = VentGroupPalette[groupIndex % VentGroupPalette.Length];
                groupIndex++;

                foreach (Vent v in group)
                {
                    VentGroupColors[v.Id] = groupColor;
                }
            }

            // Apply initial tint right when the ship loads
            lastMarkersState = FACTacticalConfig.On(FACTacticalConfig.MapSystemMarkers);
            ApplyInWorldVentTint(lastMarkersState);
        }

        private static void ApplyInWorldVentTint(bool enabled)
        {
            var ship = ShipStatus.Instance;
            if (ship == null || ship.AllVents == null) return;

            foreach (Vent vent in ship.AllVents)
            {
                if (vent == null) continue;

                Color targetColor = Color.white;
                if (enabled && VentGroupColors.TryGetValue(vent.Id, out Color groupColor))
                {
                    // Blend slightly with white so vent animations and grate details stay crisp
                    targetColor = Color.Lerp(Color.white, groupColor, 0.75f);
                }

                try
                {
                    SpriteRenderer? sr = vent.GetComponent<SpriteRenderer>() ?? vent.GetComponentInChildren<SpriteRenderer>();
                    if (sr != null) sr.color = targetColor;
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ device / sabotage / vent pictures (built once per ship)
        private static void UpdateSystemMarks(MapBehaviour map, bool wanted)
        {
            if (container == null) return;

            foreach (GameObject mark in SystemMarks)
            {
                if (mark != null) mark.SetActive(wanted);
            }
            if (!wanted) return;

            int shipId = ShipStatus.Instance.GetInstanceID();
            if (marksBuiltForShip == shipId) return;
            marksBuiltForShip = shipId;

            foreach (GameObject old in SystemMarks)
            {
                if (old != null) UnityEngine.Object.Destroy(old);
            }
            SystemMarks.Clear();

            var placed = new List<Vector3>();
            int withSprite = 0, withoutSprite = 0;

                       // 1) vitals / cameras / door log / binoculars
            foreach (var console in FACIl2Cpp.GetChildren<SystemConsole>(ShipStatus.Instance, true))
            {
                if (console == null || !console.gameObject.activeInHierarchy) continue;

                Device? device = ClassifySystemConsole(console);
                if (device == null) continue;

                if (AddIcon(map, console.transform.position, console.Image != null ? console.Image.sprite : null, DeviceColor(device.Value), placed, tintRealSprite: false)) withSprite++; else withoutSprite++;
            }

            // 2) admin tables
            foreach (var admin in FACIl2Cpp.GetChildren<MapConsole>(ShipStatus.Instance, true))
            {
                if (admin == null || !admin.gameObject.activeInHierarchy) continue;

                if (AddIcon(map, admin.transform.position, admin.Image != null ? admin.Image.sprite : null, DeviceColor(Device.Admin), placed, tintRealSprite: false)) withSprite++; else withoutSprite++;
            }

            // 3) sabotage repair panels
            int sabotagePanels = 0;
            bool taskListsReadable = false;
            foreach (var console in ShipStatus.Instance.AllConsoles)
            {
                if (console == null) continue;

                List<string>? tasks = ReadTaskNames(console);
                if (tasks == null) continue;
                taskListsReadable = true;

                foreach (string task in tasks)
                {
                    if (!SabotageTasks.ContainsKey(task)) continue;

                    if (AddIcon(map, console.transform.position, ReadSprite(console), SabotageColor, placed, tintRealSprite: false)) withSprite++; else withoutSprite++;
                    sabotagePanels++;
                    break;
                }
            }

            if (!taskListsReadable)
            {
                var doneRooms = new HashSet<SystemTypes>();
                foreach (var console in ShipStatus.Instance.AllConsoles)
                {
                    if (console == null) continue;

                    SystemTypes room = console.Room;
                    if (!SabotageRooms.Contains(room) || !doneRooms.Add(room)) continue;

                    if (AddIcon(map, console.transform.position, ReadSprite(console), SabotageColor, placed, tintRealSprite: false)) withSprite++; else withoutSprite++;
                    sabotagePanels++;
                }
            }

            // 4) color-coded vent networks + connecting lines
            int ventCount = BuildVentGroupMarks(map);

            System.Console.WriteLine($"[FAC MapOverlay]: {SystemMarks.Count} marker(s) placed ({withSprite} with real sprite, {withoutSprite} fallback square, {sabotagePanels} sabotage panel(s), {ventCount} vent(s)).");
        }

        private static int BuildVentGroupMarks(MapBehaviour map)
        {
            if (container == null || ShipStatus.Instance == null || ShipStatus.Instance.AllVents == null)
                return 0;

            Vent[] allVents = ShipStatus.Instance.AllVents;
            if (allVents.Length == 0 || VentGroupColors.Count == 0)
                return 0;

            var drawnLinks = new HashSet<long>();
            int placedVents = 0;

            foreach (Vent vent in allVents)
            {
                if (vent == null || !VentGroupColors.TryGetValue(vent.Id, out Color groupColor))
                    continue;

                Vent?[] neighbors = new Vent?[] { vent.Left, vent.Right, vent.Center };
                foreach (Vent? neighbor in neighbors)
                {
                    if (neighbor == null) continue;

                    int minId = Mathf.Min(vent.Id, neighbor.Id);
                    int maxId = Mathf.Max(vent.Id, neighbor.Id);
                    long pairKey = ((long)minId << 32) | (uint)maxId;
                    if (!drawnLinks.Add(pairKey)) continue;

                    AddVentConnectionLine(map, vent.transform.position, neighbor.transform.position, groupColor);
                }

                Sprite? ventSprite = null;
                try
                {
                    SpriteRenderer? sr = vent.GetComponent<SpriteRenderer>() ?? vent.GetComponentInChildren<SpriteRenderer>();
                    if (sr != null) ventSprite = sr.sprite;
                }
                catch { }

                AddVentIcon(map, vent.transform.position, ventSprite, groupColor);
                placedVents++;
            }

            return placedVents;
        }

        private static void AddVentIcon(MapBehaviour map, Vector3 world, Sprite? sprite, Color groupColor)
        {
            if (container == null) return;

            Sprite? shown = sprite ?? GetDotSprite();
            if (shown == null) return;

            var go = new GameObject("FAC_MapVentIcon");
            go.layer = container.layer;
            go.transform.SetParent(container.transform, false);
            go.transform.localPosition = ToMapPosition(world, -0.94f);

            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = shown;
            renderer.color = groupColor;
            try
            {
                renderer.sortingLayerID = map.HerePoint.sortingLayerID;
                renderer.sortingOrder = map.HerePoint.sortingOrder;
            }
            catch { }

            Vector3 bounds = shown.bounds.size;
            float longest = Mathf.Max(Mathf.Max(bounds.x, bounds.y), 0.01f);
            float scale = (FACTacticalConfig.IconSize() * 0.85f) / longest;
            go.transform.localScale = new Vector3(scale, scale, 1f);

            SystemMarks.Add(go);
        }

        private static void AddVentConnectionLine(MapBehaviour map, Vector3 worldA, Vector3 worldB, Color groupColor)
        {
            if (container == null) return;

            Sprite? lineSprite = GetDotSprite();
            if (lineSprite == null) return;

            Vector3 mapA = ToMapPosition(worldA, -0.92f);
            Vector3 mapB = ToMapPosition(worldB, -0.92f);
            Vector3 delta = mapB - mapA;
            float length = new Vector2(delta.x, delta.y).magnitude;
            if (length < 0.001f) return;

            var go = new GameObject("FAC_MapVentLink");
            go.layer = container.layer;
            go.transform.SetParent(container.transform, false);
            go.transform.localPosition = (mapA + mapB) * 0.5f;

            float angleDeg = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            go.transform.localRotation = Quaternion.Euler(0f, 0f, angleDeg);

            float thickness = Mathf.Max(FACTacticalConfig.IconSize() * 0.14f, 0.02f);
            go.transform.localScale = new Vector3(length, thickness, 1f);

            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = lineSprite;
            renderer.color = new Color(groupColor.r, groupColor.g, groupColor.b, 0.75f);
            try
            {
                renderer.sortingLayerID = map.HerePoint.sortingLayerID;
                renderer.sortingOrder = map.HerePoint.sortingOrder - 1;
            }
            catch { }

            SystemMarks.Add(go);
        }

        private static List<string>? ReadTaskNames(object console)
        {
            try
            {
                object? value = ReadMember(console, "TaskTypes");
                if (!(value is IEnumerable sequence)) return null;

                var names = new List<string>();
                foreach (object? item in sequence)
                {
                    if (item != null) names.Add(item.ToString() ?? string.Empty);
                }
                return names;
            }
            catch { return null; }
        }

        private static Sprite? ReadSprite(object console)
        {
            try
            {
                object? image = ReadMember(console, "Image");
                if (image is SpriteRenderer renderer && renderer != null) return renderer.sprite;
            }
            catch { }
            return null;
        }

        private static Device? ClassifySystemConsole(SystemConsole console)
        {
            string text = console.gameObject.name;
            try
            {
                var prefab = console.MinigamePrefab;
                if (prefab != null) text += " " + prefab.name + " " + prefab.ToString();
            }
            catch { }

            string lower = text.ToLowerInvariant();
            if (lower.Contains("vital")) return Device.Vitals;
            if (lower.Contains("binocular") || lower.Contains("lookout")) return Device.Binoculars;
            if (lower.Contains("doorlog") || lower.Contains("securitylog") || lower.Contains("door log")) return Device.DoorLog;
            if (lower.Contains("surveillance") || lower.Contains("camera") || lower.Contains("security")) return GameState.FungleIsActive ? Device.Binoculars : Device.Cameras;
            return null;
        }

        private static object? ReadMember(object instance, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(name, flags);
            if (property != null) return property.GetValue(instance, null);
            return type.GetField(name, flags)?.GetValue(instance);
        }

        private static bool AddIcon(MapBehaviour map, Vector3 world, Sprite? sprite, Color fallbackColor, List<Vector3> placed, bool tintRealSprite = false)
        {
            if (container == null) return false;

            foreach (Vector3 other in placed)
            {
                if ((other - world).sqrMagnitude < 1.0f) return sprite != null;
            }
            placed.Add(world);

            bool real = sprite != null;
            Sprite? shown = sprite ?? GetDotSprite();
                     if (shown == null) return false;

            var go = new GameObject("FAC_MapIcon");
            go.layer = container.layer;
            go.transform.SetParent(container.transform, false);
            go.transform.localPosition = ToMapPosition(world, -0.95f);

            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = shown;
            renderer.color = (real && !tintRealSprite) ? Color.white : fallbackColor;
            try
            {
                renderer.sortingLayerID = map.HerePoint.sortingLayerID;
                renderer.sortingOrder = map.HerePoint.sortingOrder;
            }
            catch { }

            Vector3 bounds = shown.bounds.size;
            float longest = Mathf.Max(Mathf.Max(bounds.x, bounds.y), 0.01f);
            float scale = FACTacticalConfig.IconSize() / longest;
            go.transform.localScale = new Vector3(scale, scale, 1f);

            SystemMarks.Add(go);
            return real;
        }

        // ------------------------------------------------------------------ ghost tracking (dead local player only)
        private static void UpdateGhostDots(MapBehaviour map)
        {
            if (container == null) return;

            var local = PlayerControl.LocalPlayer;
            bool show = local != null && local.Data != null && local.Data.IsDead && FACTacticalConfig.On(FACTacticalConfig.GhostMapTracking);
            if (!show)
            {
                foreach (var dot in PlayerDots.Values)
                {
                    if (dot != null && dot.gameObject.activeSelf) dot.gameObject.SetActive(false);
                }
                return;
            }

            var seen = new HashSet<byte>();
            var players = PlayerControl.AllPlayerControls;
            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (player == null || player.Data == null || player.AmOwner || player.Data.Disconnected) continue;

                seen.Add(player.PlayerId);

                if (!PlayerDots.TryGetValue(player.PlayerId, out SpriteRenderer? dot) || dot == null)
                {
                    GameObject copy = UnityEngine.Object.Instantiate(map.HerePoint.gameObject, container.transform);
                    copy.name = "FAC_MapDot";
                    copy.transform.localScale = map.HerePoint.transform.localScale * 0.8f;
                    dot = copy.GetComponent<SpriteRenderer>();
                    if (dot == null) { UnityEngine.Object.Destroy(copy); continue; }

                    ApplyColor(dot, player.Data.DefaultOutfit != null ? player.Data.DefaultOutfit.ColorId : 0);
                    PlayerDots[player.PlayerId] = dot;
                }

                if (!dot.gameObject.activeSelf) dot.gameObject.SetActive(true);
                dot.transform.localPosition = ToMapPosition(player.transform.position, -1.1f);
            }

            List<byte>? gone = null;
            foreach (var pair in PlayerDots)
            {
                if (!seen.Contains(pair.Key)) (gone ??= new List<byte>()).Add(pair.Key);
            }
            if (gone != null)
            {
                foreach (byte id in gone)
                {
                    if (PlayerDots[id] != null) UnityEngine.Object.Destroy(PlayerDots[id].gameObject);
                    PlayerDots.Remove(id);
                }
            }
        }

        private static void ApplyColor(SpriteRenderer renderer, int colorId)
        {
            try
            {
                if (!setColorsResolved)
                {
                    setColorsResolved = true;
                    Type? material = AccessTools.TypeByName("PlayerMaterial");
                    setColors = material?.GetMethod("SetColors", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(int), typeof(Renderer) }, null);
                }

                if (setColors != null)
                {
                    setColors.Invoke(null, new object[] { colorId, renderer });
                    return;
                }
            }
            catch { }

            try
            {
                if (colorId >= 0 && colorId < Palette.PlayerColors.Length) renderer.color = Palette.PlayerColors[colorId];
            }
            catch { }
        }
    }
}
