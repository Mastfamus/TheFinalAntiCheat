#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC LOBBY ENGINES (v1.0.0): the glow of the dropship engines in the lobby, blue instead of cyan (or any colour from the cfg)
    //
    //  cfg "8. Lobby Look":   TintLobbyEngines = true / false,   LobbyEngineColor = #RRGGBB   (default #2F6BFF, a clear blue)
    //
    //  How: the heartbeat (FACPluginTick) calls Tick() twice a second. While the lobby is loaded, every sprite whose object name, parent name or sprite
    //  name says engine / thruster / flame / exhaust / booster / propulsion gets SpriteRenderer.color = the chosen colour. That colour is MULTIPLIED
    //  with the original cyan picture, so blues, teals, greens and white look right, while pure red / yellow come out dark (the picture has no red in
    //  it). The colour is re-applied every half second because the lobby animations may write the sprite colour again.
    //
    //  I could not see the lobby scene, so the sprites are found by name. The first scan logs what it matched ("[FAC LobbyEngines]" lines in
    //  LogOutput.log); when nothing matched it logs the sprite names of the lobby instead, so the name list below can be fixed in one step.
    //  Client-only, local display only: nothing is sent.
    // ============================================================================
    internal static class FACLobbyEngines
    {
        private static readonly string[] EngineWords = { "engine", "thruster", "flame", "exhaust", "booster", "propuls", "jetfire", "rocket" };
        private static readonly string[] NeverWords = { "button", "text", "icon", "shadow", "outline" };

        private static readonly List<SpriteRenderer> engines = new List<SpriteRenderer>();
        private static int lobbyId;
        private static int scans;
        private static float nextTick;
        private static float nextScan;

        internal static void Tick()
        {
            if (!ExpertManagerPlugin.configLobbyEngineTint) return;

            var lobby = global::LobbyBehaviour.Instance;
            if (lobby == null)
            {
                if (lobbyId != 0)
                {
                    lobbyId = 0;
                    scans = 0;
                    engines.Clear();
                }
                return;
            }

            float now = Time.unscaledTime;
            if (now < nextTick) return;
            nextTick = now + 0.5f;

            int id = lobby.GetInstanceID();
            if (id != lobbyId)
            {
                lobbyId = id;
                scans = 0;
                nextScan = now + 1f; // let the dropship finish building itself
                engines.Clear();
            }

            if (engines.Count == 0 && scans < 6 && now >= nextScan)
            {
                scans++;
                nextScan = now + 2f;
                Scan(lobby);
            }

            Color tint = ParseColor();
            foreach (SpriteRenderer sprite in engines)
            {
                try
                {
                    if (sprite != null && sprite.color != tint) sprite.color = tint;
                }
                catch { }
            }
        }

        private static Color ParseColor()
        {
            string text = ExpertManagerPlugin.configLobbyEngineColor;
            if (!string.IsNullOrWhiteSpace(text) && ColorUtility.TryParseHtmlString(text.Trim(), out Color parsed)) return parsed;
            return new Color(0.18f, 0.42f, 1f, 1f);
        }

        private static string Identity(SpriteRenderer sprite)
        {
            var text = new StringBuilder(sprite.gameObject.name);
            Transform? parent = sprite.transform.parent;
            for (int i = 0; i < 3 && parent != null; i++)
            {
                text.Append('/').Append(parent.name);
                parent = parent.parent;
            }
            if (sprite.sprite != null) text.Append('/').Append(sprite.sprite.name);
            return text.ToString();
        }

        private static bool Contains(string lower, string[] words)
        {
            foreach (string word in words)
            {
                if (lower.Contains(word)) return true;
            }
            return false;
        }

        private static void Scan(global::LobbyBehaviour lobby)
        {
            try
            {
                Scene scene = lobby.gameObject.scene;
                var seen = new HashSet<string>();
                var otherNames = new List<string>();

                foreach (SpriteRenderer sprite in FACMenuLook.SceneComponents<SpriteRenderer>(scene))
                {
                    if (sprite == null) continue;

                    string identity = Identity(sprite);
                    string lower = identity.ToLowerInvariant();

                    if (Contains(lower, EngineWords) && !Contains(lower, NeverWords))
                    {
                        engines.Add(sprite);
                    }
                    else if (otherNames.Count < 40 && seen.Add(sprite.gameObject.name))
                    {
                        otherNames.Add(sprite.gameObject.name);
                    }
                }

                if (engines.Count > 0)
                {
                    var names = new List<string>();
                    foreach (SpriteRenderer sprite in engines)
                    {
                        if (names.Count < 12) names.Add(Identity(sprite));
                    }
                    System.Console.WriteLine($"[FAC LobbyEngines]: tinting {engines.Count} engine sprite(s) {ExpertManagerPlugin.configLobbyEngineColor}: {string.Join(" | ", names)}");
                }
                else if (scans >= 3)
                {
                    System.Console.WriteLine("[FAC LobbyEngines]: no sprite with an engine-like name in the lobby. Sprites there: " + string.Join(", ", otherNames));
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC LobbyEngines]: scan failed: " + ex.Message);
            }
        }
    }
}
