using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace RoMulti
{
    // One Roblox with its own extensions. The background card runs in its own Windows session.
    internal sealed class DesktopCard
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsBackground { get; set; }
        public List<string> ExtensionIds { get; set; }
        public bool PoppedOut { get; set; }
        public bool KeepAwake { get; set; }
        public bool FirstStepsClosed { get; set; }

        public DesktopCard()
        {
            Name = "";
            ExtensionIds = new List<string>();
        }
    }

    internal static class ExtensionPolicy
    {
        public const string FischMacroId = "fisch-macro";

        // These react to a key or move the mouse whichever window is in front, so only one copy may run.
        public static bool TakesMouse(string extensionId)
        {
            return string.Equals(extensionId, FischMacroId, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Cards and their extension settings: <root>\cards.json and <root>\<card>\<extension>\.
    internal static class DesktopCardStore
    {
        private static readonly Regex ValidId = new Regex("^[0-9a-f]{32}\\z", RegexOptions.CultureInvariant);

        public static string DefaultRoot()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoMulti", "Desktops");
        }

        public static string NewId()
        {
            return Guid.NewGuid().ToString("N");
        }

        public static bool IsValidId(string id)
        {
            return id != null && ValidId.IsMatch(id);
        }

        private static string CardsFile(string root)
        {
            return Path.Combine(root, "cards.json");
        }

        private static string CardDir(string root, string cardId)
        {
            if (!IsValidId(cardId)) throw new ArgumentException("Invalid card id.");
            return Path.Combine(root, cardId);
        }

        public static string DataDir(string root, string cardId, string extensionId)
        {
            if (!ExtensionInstaller.IsValidExtensionId(extensionId)) throw new ArgumentException("Invalid extension id.");
            return Path.Combine(CardDir(root, cardId), extensionId);
        }

        // Folders whose saved cards could not be read. Saving there would replace cards that nobody has seen.
        private static readonly HashSet<string> Unread = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static bool CouldNotRead(string root)
        {
            return Unread.Contains(root);
        }

        public static List<DesktopCard> Load(string root, out string problem)
        {
            var cards = Read(root, out problem);
            if (problem != null && File.Exists(CardsFile(root))) Unread.Add(root);
            else Unread.Remove(root);
            return cards;
        }

        private static List<DesktopCard> Read(string root, out string problem)
        {
            problem = null;
            string file = CardsFile(root);
            if (!File.Exists(file)) return new List<DesktopCard>();
            try
            {
                var cards = new JavaScriptSerializer().Deserialize<List<DesktopCard>>(ReadShared(file));
                if (cards == null || cards.Any(c => c == null || !IsValidId(c.Id)))
                    throw new InvalidDataException("A card is damaged.");
                foreach (var card in cards)
                {
                    card.Name = card.Name ?? "";
                    card.ExtensionIds = (card.ExtensionIds ?? new List<string>())
                        .Where(ExtensionInstaller.IsValidExtensionId)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
                return cards;
            }
            catch (Exception ex)
            {
                if (ex is IOException && !(ex is InvalidDataException) || ex is UnauthorizedAccessException)
                {
                    problem = "The saved cards could not be read: " + ex.Message;
                    return new List<DesktopCard>();
                }
                string aside = file + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
                problem = "The saved cards are damaged. They were kept as " + Path.GetFileName(aside) + ".";
                try { File.Move(file, aside); }
                catch (IOException) { problem = "The saved cards are damaged."; }
                catch (UnauthorizedAccessException) { problem = "The saved cards are damaged."; }
                return new List<DesktopCard>();
            }
        }

        private static string ReadShared(string file)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return File.ReadAllText(file, Encoding.UTF8); }
                catch (IOException) { if (attempt == 5) throw; }
                Thread.Sleep(50);
            }
        }

        public static bool Save(string root, IList<DesktopCard> cards)
        {
            if (CouldNotRead(root)) return false;
            string file = CardsFile(root), temp = file + ".tmp";
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(cards), Encoding.UTF8);
                if (File.Exists(file)) File.Replace(temp, file, null, true);
                else File.Move(temp, file);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Gives a card its own copy of the settings from the Extensions tab. Does nothing when it already has one.
        public static string CopySettingsOnce(string extensionsRoot, string root, DesktopCard card, string extensionId)
        {
            string target = DataDir(root, card.Id, extensionId);
            if (Directory.Exists(target)) return null;
            string source = Path.Combine(extensionsRoot, extensionId, "data"), temp = target + ".copying";
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
                Directory.CreateDirectory(temp);
                if (Directory.Exists(source)) CopyFolder(source, temp);
                if (card.IsBackground && ExtensionPolicy.TakesMouse(extensionId))
                    DropScreenPositions(Path.Combine(temp, "fischmacro-config.json"));
                Directory.Move(temp, target);
                return null;
            }
            catch (IOException ex) { return "The extension settings could not be copied: " + ex.Message; }
            catch (UnauthorizedAccessException ex) { return "The extension settings could not be copied: " + ex.Message; }
        }

        private static void CopyFolder(string source, string target)
        {
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            foreach (string folder in Directory.GetDirectories(source))
            {
                string inside = Path.Combine(target, Path.GetFileName(folder));
                Directory.CreateDirectory(inside);
                CopyFolder(folder, inside);
            }
        }

        // The background desktop has another size and no taskbar. FischMacro uses its defaults for missing boxes.
        private static void DropScreenPositions(string config)
        {
            if (!File.Exists(config)) return;
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Dictionary<string, object> values;
            try { values = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(config, Encoding.UTF8)); }
            catch (ArgumentException) { return; } // damaged: the extension handles that itself, as today
            catch (InvalidOperationException) { return; }
            if (values == null) return;
            values.Remove("FishArea");
            values.Remove("ShakeArea");
            File.WriteAllText(config, json.Serialize(values), new UTF8Encoding(false));
        }

        public static string DeleteCard(string root, string cardId)
        {
            return DeleteFolder(CardDir(root, cardId));
        }

        public static string DeleteExtensionData(string root, string cardId, string extensionId)
        {
            return DeleteFolder(DataDir(root, cardId, extensionId));
        }

        private static string DeleteFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                return null;
            }
            catch (IOException ex) { return ex.Message; }
            catch (UnauthorizedAccessException ex) { return ex.Message; }
        }
    }
}
