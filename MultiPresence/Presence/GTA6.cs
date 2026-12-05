using MultiPresence.Infrastructure;
using MultiPresence.Runtime;
using DiscordRPC;
using System.Diagnostics;

namespace MultiPresence.Presence
{
    public class GTA6
    {
        private const string ProcessName = "game_scarlett_master";
        private const string ConfigPath = "Assets/config/Grand Theft Auto VI.json";

        private static DiscordRpcClient? discord;
        private static DiscordStatusUpdater? updater;

        public static void DoAction()
        {
            GetPID();
            discord = new DiscordRpcClient("1543790165286387713");
            InitializeDiscord();
            updater = new DiscordStatusUpdater(ConfigPath);
            PresenceRuntime.Start(nameof(GTA6), ProcessName, RPC);
        }

        private static void GetPID()
        {
            try
            {
                ProcessMonitor.TryAttach(ProcessName);
            }
            catch
            {
                // nothing?
            }
        }

        private static async Task RPC()
        {
            if (ProcessMonitor.IsRunning(ProcessName))
            {
                try
                {
                    var placeholders = await PlaceholderHelper.GetPlaceholders(GeneratePlaceholders);
                    PlaceholderHelper.UpdateDiscordStatus(discord, updater, "Grand Theft Auto VI", placeholders);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    _ = exception;
                }
            }
            else
            {
                discord?.Deinitialize();
                updater?.Dispose();
                PresenceRuntime.RequestDetection();
            }
        }

        private static async Task<Dictionary<string, object>> GeneratePlaceholders()
        {
            return new Dictionary<string, object>
            {
                { "state", "In Game" }
            };
        }

        private static void InitializeDiscord()
        {
            if (discord == null)
            {
                throw new InvalidOperationException("GTA6: presence is not initialized.");
            }

            discord.Initialize();
        }
    }
}
