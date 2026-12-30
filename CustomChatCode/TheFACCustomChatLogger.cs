#nullable enable
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AmongUsPCMod
{
    public static class FACChatLogger
    {
        private static string GroupMessagesLogPath = "";
        private static bool initialized = false;

        /// <summary>
        /// Initializes the log paths. Called once during the plugin's Awake or Start phase.
        /// </summary>
        public static void Initialize(string dataFolder)
        {
            try
            {
                GroupMessagesLogPath = Path.Combine(dataFolder, "CheatGroupMessages.txt");

                if (!File.Exists(GroupMessagesLogPath))
                {
                    File.WriteAllText(GroupMessagesLogPath, "#Chat History\n\n", Encoding.UTF8);
                }
                initialized = true;
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[FAC Logger Error] Initialization failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Appends a raw transaction line directly into the local text log.
        /// </summary>
        /// <param name="direction">"sent" for outbound, "recv" for inbound network packets.</param>
        public static void AppendGroupLog(string direction, string name, string text)
        {
            if (!initialized || string.IsNullOrEmpty(GroupMessagesLogPath)) return;

            try
            {
                string cleanName = StripTags(name);
                string cleanText = StripTags(text);
                
                // Formats as clean, standard readable plaintext for local archival storage
                string logLine = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{direction}] {cleanName}: {cleanText}";
                
                File.AppendAllText(GroupMessagesLogPath, logLine + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private static string StripTags(string text)
        {
            return string.IsNullOrEmpty(text) ? string.Empty : Regex.Replace(text, "<[^>]*>", string.Empty);
        }
    }
}
