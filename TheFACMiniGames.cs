#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC LOBBY MINI-GAMES AND POLLS (v1.0.0)
    //
    //    /anagram          anyone: guess the scrambled word by typing it in the chat
    //    /gno              anyone starts it, ONLY the starter answers: guess a number from 1 to 100
    //    /mappoll          host + admins: "which map next?" poll
    //    /poll q? A: x B: y  host + admins: universal poll
    //    /vote<letter>     anyone: vote in the running poll  (/votea, /vote a)
    //    /endpoll          host + admins: close the poll early
    //    /minigames on|off host: switch the two games
    //
    //  Rules: LOBBY ONLY, the host's client is the game master. Everything is ordinary vanilla game chat sent through the existing
    //  outgoing chat queue (ExpertManagerPlugin.SendSteamChatMessage): no custom RPC of any kind leaves the host. Players type plain
    //  chat messages, the host reads them in ChatController.AddChat (it receives every message anyway).
    // ============================================================================
    internal static class FACMiniGames
    {
        // ------------------------------------------------------------------ config
        internal static ConfigEntry<bool>? EnableAnagram;
        internal static ConfigEntry<bool>? EnableNumberGame;
        internal static ConfigEntry<int>? AnagramWordLength;
        internal static ConfigEntry<int>? NumberGameGuesses;
        internal static ConfigEntry<int>? CooldownSeconds;
        internal static ConfigEntry<int>? GameTimeoutSeconds;
        internal static ConfigEntry<int>? PollDurationSeconds;

        internal static void InitConfig(ConfigFile config)
        {
            const string section = "Mini-Games (lobby only)";
            EnableAnagram = config.Bind(section, "EnableAnagram", true, "True = /anagram works in the lobby (host reads the chat guesses).");
            EnableNumberGame = config.Bind(section, "EnableNumberGame", true, "True = /gno (guess the number) works in the lobby.");
            AnagramWordLength = config.Bind(section, "AnagramWordLength", 5, "Length (in letters) of the word the anagram game picks. Built-in words cover 4 to 9.");
            NumberGameGuesses = config.Bind(section, "NumberGameGuesses", 7, "How many guesses the number game allows (7 is enough to always win with a smart strategy).");
            CooldownSeconds = config.Bind(section, "CooldownSeconds", 20, "Minimum seconds between two mini-games (stops chat spam).");
            GameTimeoutSeconds = config.Bind(section, "GameTimeoutSeconds", 90, "A mini-game nobody solves ends by itself after this many seconds.");
            PollDurationSeconds = config.Bind(section, "PollDurationSeconds", 60, "How long a /poll or /mappoll stays open (/endpoll closes it early).");
        }

        internal static bool IsEnabled =>
            (EnableAnagram != null && EnableAnagram.Value) || (EnableNumberGame != null && EnableNumberGame.Value);

        private static int Cooldown => Math.Max(5, CooldownSeconds != null ? CooldownSeconds.Value : 30);
        private static int Timeout => Math.Max(15, GameTimeoutSeconds != null ? GameTimeoutSeconds.Value : 90);

        // ------------------------------------------------------------------ state
        private sealed class AnagramState
        {
            public string Word = "";
            public float EndsAt;
        }

        private sealed class NumberState
        {
            public int Target;
            public byte OwnerSlot;
            public string OwnerName = "";
            public int GuessesLeft;
            public int GuessesUsed;
            public float EndsAt;
        }

        private sealed class PollOption
        {
            public char Letter;
            public string Text = "";
        }

        private sealed class PollState
        {
            public string Question = "";
            public readonly List<PollOption> Options = new List<PollOption>();
            public readonly Dictionary<byte, char> Votes = new Dictionary<byte, char>();
            public float EndsAt;
        }

        private static AnagramState? anagram;
        private static NumberState? numberGame;
        private static PollState? poll;

        private static float nextGameAllowedAt;
        private static float lastNoticeAt = -100f;
        private static readonly System.Random random = new System.Random();

        private static bool AmHost => AmongUsClient.Instance != null && AmongUsClient.Instance.AmHost;
        private static bool InLobby => global::LobbyBehaviour.Instance != null && global::ShipStatus.Instance == null;

        // ------------------------------------------------------------------ small helpers
        private static bool IsStaff(PlayerControl player)
        {
            try { return player.AmOwner || FACAdminProxyEngine.IsVerifiedAdmin(player); }
            catch { return false; }
        }

        private static string CleanName(PlayerControl player)
        {
            string name = player.Data != null ? (player.Data.PlayerName ?? "Player") : "Player";
            return name.Replace("<", "").Replace(">", "");
        }

        /// <summary>The player's name in the player's own in-game color.</summary>
        private static string ColoredName(PlayerControl player)
        {
            string name = CleanName(player);
            try
            {
                if (player.Data != null && player.Data.DefaultOutfit != null)
                {
                    int colorId = player.Data.DefaultOutfit.ColorId;
                    if (colorId >= 0 && colorId < Palette.PlayerColors.Length)
                    {
                        Color32 c = Palette.PlayerColors[colorId];
                        return $"{name}";
                    }
                }
            }
            catch { }
            return name;
        }

        /// <summary>Public chat (queued, 3 s apart by the existing chat queue). Long text is cut into short messages.</summary>
        private static void Say(params string[] lines)
        {
            const int maxChunk = 92; // the vanilla chat box is ~100 characters
            var chunk = new StringBuilder();
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (chunk.Length > 0 && chunk.Length + 1 + line.Length > maxChunk)
                {
                    ExpertManagerPlugin.SendSteamChatMessage(chunk.ToString());
                    chunk.Clear();
                }

                if (chunk.Length > 0) chunk.Append('\n');
                chunk.Append(line);
            }

            if (chunk.Length > 0) ExpertManagerPlugin.SendSteamChatMessage(chunk.ToString());
        }

        /// <summary>Reply to whoever typed a command: the host sees it locally, remote players get a (rate limited) public line.</summary>
        private static void Notice(PlayerControl who, string message)
        {
            if (who.AmOwner)
            {
                ExpertManagerPlugin.SendLocalCommandFeedback("<color=#FFFF00>[THE FAC]: " + message + "</color>");
                return;
            }

            float now = Time.unscaledTime;
            if (now - lastNoticeAt < 8f) return;
            lastNoticeAt = now;
            Say("THE FAC: " + message + "");
        }

        // ------------------------------------------------------------------ entry points
        /// <summary>
        /// Handles one chat line that starts with "/". Returns true when it was a mini-game / poll command (consumed).
        /// Called for the host's own typed commands (Commands.cs) and for remote players' messages (the AddChat hook below).
        /// </summary>
        internal static bool TryHandleCommand(PlayerControl? sender, string rawText)
        {
            if (sender == null || string.IsNullOrWhiteSpace(rawText) || !AmHost || ExpertManagerPlugin.PassiveMode) return false;

            string text = rawText.Trim();
            if (!text.StartsWith("/", StringComparison.Ordinal)) return false;

            string lower = text.ToLowerInvariant();
            string[] parts = lower.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string command = parts[0];

            Match vote = Regex.Match(lower, @"^/vote\s*([a-z])\s*$");
            if (vote.Success)
            {
                CastVote(sender, char.ToUpperInvariant(vote.Groups[1].Value[0]));
                return true;
            }

            switch (command)
            {
                case "/minigames":
                    if (!sender.AmOwner) return false;
                    SetEnabledFromCommand(parts.Length > 1 ? parts[1] : "status");
                    return true;

                case "/lt":
                case "/lobbytime":
                    TheFACGameStartManager.ReplyLobbyTime(sender); // anyone may ask; the host answers in the chat (5 s global cooldown)
                    return true;

                case "/anagram":
                    StartAnagram(sender);
                    return true;

                case "/gno":
                    StartNumberGame(sender);
                    return true;

                case "/mappoll":
                    if (!RequireStaffAndLobby(sender)) return true;
                    StartMapPoll(sender);
                    return true;

                case "/poll":
                    if (!RequireStaffAndLobby(sender)) return true;
                    StartCustomPoll(sender, text.Length > 5 ? text.Substring(5).Trim() : string.Empty);
                    return true;

                case "/endpoll":
                    if (!IsStaff(sender)) { Notice(sender, "Only the host and admins can close a poll."); return true; }
                    if (poll == null) Notice(sender, "There is no poll running.");
                    else ClosePoll(announce: true);
                    return true;
            }

            return false;
        }

        private static bool RequireStaffAndLobby(PlayerControl sender)
        {
            if (!IsStaff(sender) && !FACAdminProxyEngine.IsVip(sender)) { Notice(sender, "Only the host, admins and VIPs can start polls."); return false; }
            if (!InLobby) { Notice(sender, "Polls only work in the lobby."); return false; }
            if (poll != null) { Notice(sender, "A poll is already running (use /endpoll to close it)."); return false; }
            return true;
        }

        /// <summary>Plain chat message (no slash): a guess for the running game.</summary>
        internal static void OnChatMessage(PlayerControl? sender, string? chatText)
        {
            if (sender == null || string.IsNullOrWhiteSpace(chatText)) return;
            if (!AmHost || ExpertManagerPlugin.PassiveMode || ExpertManagerPlugin.IsAutomatedChatSend) return; // never read our own announcements

            string text = chatText!.Trim();

            if (text.StartsWith("/", StringComparison.Ordinal))
            {
                if (!sender.AmOwner) TryHandleCommand(sender, text); // host-typed commands arrive through Commands.cs instead
                return;
            }

            if (!InLobby) return;

            if (anagram != null) CheckAnagramGuess(sender, text);
            if (numberGame != null) CheckNumberGuess(sender, text);
        }

        internal static void Tick()
        {
            if (anagram == null && numberGame == null && poll == null) return;
            if (!AmHost) return;

            float now = Time.unscaledTime;

            if (anagram != null && now >= anagram.EndsAt)
            {
                string word = anagram.Word;
                anagram = null;
                nextGameAllowedAt = now + Cooldown;
                Say("Time's up! Nobody found it. The word was " + word + ".");
            }

            if (numberGame != null && now >= numberGame.EndsAt)
            {
                int target = numberGame.Target;
                numberGame = null;
                nextGameAllowedAt = now + Cooldown;
                Say("Time's up! The number was " + target + ".");
            }

            if (poll != null && now >= poll.EndsAt) ClosePoll(announce: true);
        }

        internal static void ResetAll()
        {
            anagram = null;
            numberGame = null;
            poll = null;
            nextGameAllowedAt = 0f;
        }

        private static void SetEnabledFromCommand(string argument)
        {
            if (EnableAnagram == null || EnableNumberGame == null) return;

            if (argument == "on" || argument == "off")
            {
                bool on = argument == "on";
                EnableAnagram.Value = on;
                EnableNumberGame.Value = on;
            }

            ExpertManagerPlugin.SendLocalCommandFeedback(
                $"<color=#00FFFF>[THE FAC]: Mini-games: anagram {(EnableAnagram.Value ? "ON" : "OFF")}, number game {(EnableNumberGame.Value ? "ON" : "OFF")}. Use /minigames on|off.</color>");
        }

        // ============================================================================ common start checks
        private static bool CanStartGame(PlayerControl sender, bool gameEnabled)
        {
            if (!gameEnabled) { Notice(sender, "That mini-game is switched off (/minigames on)."); return false; }
            if (!InLobby) { Notice(sender, "Mini-games only work in the lobby."); return false; }

            if (anagram != null || numberGame != null)
            {
                Notice(sender, "A mini-game is already running, finish it first.");
                return false;
            }

            float wait = nextGameAllowedAt - Time.unscaledTime;
            if (wait > 0f)
            {
                Notice(sender, $"Mini-games are on cooldown for {Mathf.CeilToInt(wait)} more seconds.");
                return false;
            }

            return true;
        }

        // ============================================================================ ANAGRAM
        private static void StartAnagram(PlayerControl sender)
        {
            if (!CanStartGame(sender, EnableAnagram != null && EnableAnagram.Value)) return;

            string word = PickWord(AnagramWordLength != null ? AnagramWordLength.Value : 5);
            string scrambled = Scramble(word);

            anagram = new AnagramState { Word = word, EndsAt = Time.unscaledTime + Timeout };
            nextGameAllowedAt = Time.unscaledTime + Cooldown;

            Say("Can you guess what the scrambled word is? Well let's find out!",
                $"The word is: {scrambled}. Here's a hint: it starts with {word[0]}.");
        }

        private static void CheckAnagramGuess(PlayerControl sender, string text)
        {
            if (anagram == null) return;

            string guess = Regex.Replace(text.ToLowerInvariant(), @"[^\p{L}]", "");
            if (guess.Length == 0 || guess != anagram.Word) return;

            string word = anagram.Word;
            anagram = null;
            nextGameAllowedAt = Time.unscaledTime + Cooldown;
            Say($"{ColoredName(sender)} has guessed the word correctly! It was {word}.");
        }

        private static string PickWord(int wantedLength)
        {
            List<string> all = LoadWords();
            List<string> exact = all.Where(w => w.Length == wantedLength).ToList();

            if (exact.Count == 0)
            {
                // no word of that length: use the closest length that has words
                int bestLength = all.Select(w => w.Length).Distinct().OrderBy(l => Math.Abs(l - wantedLength)).First();
                exact = all.Where(w => w.Length == bestLength).ToList();
            }

            return exact[random.Next(exact.Count)];
        }

        private static string Scramble(string word)
        {
            char[] letters = word.ToCharArray();
            for (int attempt = 0; attempt < 40; attempt++)
            {
                for (int i = letters.Length - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    char swap = letters[i];
                    letters[i] = letters[j];
                    letters[j] = swap;
                }

                string candidate = new string(letters);
                if (!string.Equals(candidate, word, StringComparison.OrdinalIgnoreCase)) return candidate;
            }

            return word.Length > 1 ? word.Substring(1) + word[0] : word; // never show the word itself
        }

        private static List<string>? cachedWords;

        private static List<string> LoadWords()
        {
            if (cachedWords != null) return cachedWords;

            var words = new List<string>();
            foreach (string w in BuiltInWords.Split(new[] { ' ', '\n', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries))
                words.Add(w.Trim().ToLowerInvariant());

            // optional: TheFAC_Data/AnagramWords.txt, one word per line, added to the list
            try
            {
                string path = Path.Combine(ExpertManagerPlugin.FAC_DataFolder, "AnagramWords.txt");
                if (File.Exists(path))
                {
                    foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        string clean = line.Trim().ToLowerInvariant();
                        if (clean.Length < 3 || clean.Length > 12 || clean.StartsWith("#")) continue;
                        if (clean.All(char.IsLetter) && clean.Distinct().Count() >= 3) words.Add(clean);
                    }
                }
            }
            catch { }

            cachedWords = words.Where(w => w.Length >= 3 && w.Distinct().Count() >= 3).Distinct().ToList();
            return cachedWords;
        }

        private const string BuiltInWords =
            "food ship vent task body dead bat cow fuel wire card scan swim moon star mars lamp door moni room kill vote sneak trade " +
            "crew meet dark cold fire wind slump structure rain snow rock sand tree leaf bird fish frog wolf bear duck pier hostage comfort alarm precede" +
            "alien money comet earth robot laser vain flawed effort radar pilot cargo cabin storm cloud river ocean beach ghost gulag " +
            "space light sleep panics taff monstrous water crash trick fuels weapon shield engine reactor sector scanner " +
            "table chair plant mouse watch phone neighbour pizza candy sugar lemon apple grape melon peach berry bread " +
            "tiger zebra panda koala snake shame advertise horse sheep camel eagle shark whale squid " +
            "planet rocket galaxy meteor accident engine impact orbits signal system gadget button wallet pencil " +
            "banana orange purple yellow silver golden forest winner thunder bridge candle mirror rabbit turtle spider " +
            "castle pirate dragon wizard knight sword shield garden window pillow blanket jungle desert island " +
            "crewmate impostor medbay vitals cameras oinkers hallway storage thruster upload download cipher message " +
            "monster library diamond journey mystery volcano penguin giraffe octopus balloon cookie " +
            "security corridor electric emergency shuffle teleport asteroid spaceship universe adventure mastfamus " +
            "navigation calibrate sabotage elevator satellite dinosaur chocolate password " +
            "astronaut detective telescope blueberry spaceship crocodile butterfly";

        // ============================================================================ NUMBER GAME
        private static readonly string[] TooHigh =
        {
            "Go get some binoculars your guess is too high."
            
        };
/*
"Good that we're austronauts bc your guess is in outer space!",
            "I don't think putting your guess onto the geyser was a good idea.",
            "Oh cool, the airshit will finally be useful for once bc your guess flew away high into the sky!"
*/
        private static readonly string[] TooLow =
        {
            "Go get a shovel your guess is too low!"
        };
/* "Where is the bucket? Your guess is deep within a well",
            "Go get the fishing rod! Your guess is at the bottom of the ocean.",
            "Oh cool, the airshit will finally be useful for once bc your guess flew away deep within a cave!",
            "Uh.. i think we've gone too deep inside the jungle! Go UP!"
*/
        private static void StartNumberGame(PlayerControl sender)
        {
            if (!CanStartGame(sender, EnableNumberGame != null && EnableNumberGame.Value)) return;

            int guesses = Math.Max(3, NumberGameGuesses != null ? NumberGameGuesses.Value : 7);
            numberGame = new NumberState
            {
                Target = random.Next(1, 101),
                OwnerSlot = sender.PlayerId,
                OwnerName = ColoredName(sender),
                GuessesLeft = guesses,
                EndsAt = Time.unscaledTime + Timeout
            };
            nextGameAllowedAt = Time.unscaledTime + Cooldown;

            Say("Can you guess the number? It's from ONE to 100 (including both numbers).",
                $"Only {numberGame.OwnerName} can answer. You have {guesses} guesses. Type your number in the chat!");
        }

        private static void CheckNumberGuess(PlayerControl sender, string text)
        {
            NumberState? game = numberGame;
            if (game == null || sender.PlayerId != game.OwnerSlot) return; // only the player who started it may answer

            if (!int.TryParse(text.Trim(), out int guess) || guess < 1 || guess > 100) return;

            game.GuessesLeft--;
            game.GuessesUsed++;

            if (guess == game.Target)
            {
                numberGame = null;
                nextGameAllowedAt = Time.unscaledTime + Cooldown;
                Say($"{game.OwnerName} guessed the number {game.Target} correctly in {game.GuessesUsed} " + (game.GuessesUsed == 1 ? "try!" : "tries!"));
                return;
            }

            if (game.GuessesLeft <= 0)
            {
                numberGame = null;
                nextGameAllowedAt = Time.unscaledTime + Cooldown;
                Say($"Out of guesses! The number was {game.Target}.");
                return;
            }

            string hint = guess > game.Target ? TooHigh[random.Next(TooHigh.Length)] : TooLow[random.Next(TooLow.Length)];
            Say($"{hint} Guesses left: {game.GuessesLeft}");
        }

        // ============================================================================ POLLS
        private static void StartMapPoll(PlayerControl sender)
        {
            var state = new PollState { Question = "Which map should we play on next?", EndsAt = Time.unscaledTime + PollTime() };
            state.Options.Add(new PollOption { Letter = 'A', Text = "The Skeld" });
            state.Options.Add(new PollOption { Letter = 'B', Text = "Mira HQ" });
            state.Options.Add(new PollOption { Letter = 'C', Text = "Polus" });
            state.Options.Add(new PollOption { Letter = 'D', Text = "Airship" });
            state.Options.Add(new PollOption { Letter = 'E', Text = "Fungal " });
            poll = state;

            var lines = new List<string> { state.Question };
            foreach (PollOption option in state.Options) lines.Add($"{option.Letter}: {option.Text}");
            lines.Add("#USE /vote(LETTER) TO VOTE, NOT JUST THE MAP LETTER!!#");
            Say(lines.ToArray());
        }

        private static void StartCustomPoll(PlayerControl sender, string argument)
        {
            int questionEnd = argument.IndexOf('?');
            if (questionEnd < 1)
            {
                Notice(sender, "Usage: /poll Your question? A: first option B: second option C: third option");
                return;
            }

            string question = argument.Substring(0, questionEnd + 1).Trim().Replace("<", "").Replace(">", "");
            string optionText = argument.Substring(questionEnd + 1);

            MatchCollection markers = Regex.Matches(optionText, @"(?<![\p{L}\p{N}])([A-Za-z])\s*[:\)]\s*");
            var state = new PollState { Question = question, EndsAt = Time.unscaledTime + PollTime() };

            for (int i = 0; i < markers.Count; i++)
            {
                int textStart = markers[i].Index + markers[i].Length;
                int textEnd = i + 1 < markers.Count ? markers[i + 1].Index : optionText.Length;
                string text = optionText.Substring(textStart, textEnd - textStart).Trim().Replace("<", "").Replace(">", "");
                char letter = char.ToUpperInvariant(markers[i].Groups[1].Value[0]);

                if (text.Length == 0 || state.Options.Any(o => o.Letter == letter)) continue;
                if (text.Length > 40) text = text.Substring(0, 40);
                state.Options.Add(new PollOption { Letter = letter, Text = text });
            }

            if (state.Options.Count < 2 || state.Options.Count > 8)
            {
                Notice(sender, "A poll needs 2 to 8 options. Usage: /poll Your question? A: first option B: second option");
                return;
            }

            poll = state;

            var lines = new List<string> { question };
            foreach (PollOption option in state.Options) lines.Add($"{option.Letter}: {option.Text}");
            lines.Add("#USE /vote(LETTER) TO VOTE, NOT JUST THE LETTER!!#");
            Say(lines.ToArray());
        }

        private static float PollTime()
        {
            return Math.Max(15, PollDurationSeconds != null ? PollDurationSeconds.Value : 60);
        }

        private static void CastVote(PlayerControl sender, char letter)
        {
            PollState? current = poll;
            if (current == null) return; // no poll: stay silent (a stray "/vote a" must not spam)
            if (!InLobby) return;

            if (!current.Options.Any(o => o.Letter == letter))
            {
                Notice(sender, $"There is no option {letter} in this poll.");
                return;
            }

            current.Votes[sender.PlayerId] = letter; // one vote per player, changing it replaces the old one
        }

        private static void ClosePoll(bool announce)
        {
            PollState? finished = poll;
            poll = null;
            if (finished == null || !announce) return;

            var counts = new Dictionary<char, int>();
            foreach (PollOption option in finished.Options) counts[option.Letter] = 0;
            foreach (char vote in finished.Votes.Values)
            {
                if (counts.ContainsKey(vote)) counts[vote]++;
            }

            // Every chat line the host sends is one RPC, 2.1 s apart. The old result list used one line per option (7 lines for the map poll, every
            // option wrapped in colour tags), so the results were still being sent when the host pressed Start: that is how a poll "banned" the host
            // at its end (see ExpertManagerPlugin.CanSendPublicChatNow). Now the options are packed several to a line without the colour tags.
            var lines = new List<string> { "Poll closed! " + finished.Question };

            var pieces = new List<string>();
            foreach (PollOption option in finished.Options)
                pieces.Add($"{option.Letter}: {PlainText(option.Text)} - {counts[option.Letter]}");

            var line = new StringBuilder();
            foreach (string piece in pieces)
            {
                if (line.Length > 0 && line.Length + 3 + piece.Length > 88)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }
                if (line.Length > 0) line.Append(" | ");
                line.Append(piece);
            }
            if (line.Length > 0) lines.Add(line.ToString());

            int best = counts.Values.Max();
            if (best == 0)
            {
                lines.Add("Nobody voted.");
            }
            else
            {
                List<PollOption> winners = finished.Options.Where(o => counts[o.Letter] == best).ToList();
                if (winners.Count == 1) lines.Add($"Winner: {winners[0].Letter}: {PlainText(winners[0].Text)}");
                else lines.Add("It's a tie between " + string.Join(" and ", winners.Select(o => o.Letter.ToString())) + "!");
            }

            Say(lines.ToArray());
        }

        // option text without rich-text tags (they cost characters in a 100 character chat line)
        private static string PlainText(string text)
        {
            return Regex.Replace(text ?? string.Empty, "<[^>]*>", string.Empty).Trim();
        }
    }

    // ----------------------------------------------------------------------------
    //  Reads every chat message that reaches the host (guesses, and slash commands typed by other players)
    // ----------------------------------------------------------------------------
    [HarmonyPatch(typeof(global::ChatController), nameof(global::ChatController.AddChat))]
    internal static class FACMiniGameChatHook
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)] // after the word scrubber (Priority.First), so guesses are read exactly as everyone will see them
        public static void Prefix([HarmonyArgument(0)] global::PlayerControl sender, [HarmonyArgument(1)] string chatText)
        {
            try { FACMiniGames.OnChatMessage(sender, chatText); }
            catch { }
        }
    }

    // Games and polls never outlive the lobby
    [HarmonyPatch]
    internal static class FACMiniGameLifecycle
    {
        [HarmonyPatch(typeof(global::LobbyBehaviour), nameof(global::LobbyBehaviour.Start))]
        [HarmonyPostfix]
        public static void OnLobbyStart() => FACMiniGames.ResetAll();

        [HarmonyPatch(typeof(global::ShipStatus), nameof(global::ShipStatus.Begin))]
        [HarmonyPostfix]
        public static void OnMatchStart()
        {
            FACMiniGames.ResetAll();
            ExpertManagerPlugin.ClearPublicChatQueue("a round started (mini-games / polls work only in the lobby)");
        }
    }
}
