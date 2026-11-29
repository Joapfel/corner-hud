using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace CornerHud
{
    internal sealed class StartupPreference
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string SettingsKey = @"Software\CornerHUD";
        private const string EntryName = "CornerHUD";
        private const string Configured = "StartupConfigured";
        private readonly string command;

        public bool? Enabled { get; private set; }

        public StartupPreference(string executable, string options, bool fromStartup)
        {
            command = "\"" + executable + "\" --startup" + options;
            try
            {
                Enabled = Read();
                if (fromStartup)
                    return;
                using (RegistryKey settings = Registry.CurrentUser.CreateSubKey(SettingsKey))
                {
                    if (settings.GetValue(Configured) != null)
                        return;
                    if (Enabled.Value || Write(true))
                        settings.SetValue(Configured, 1, RegistryValueKind.DWord);
                }
                Enabled = Read();
            }
            catch (Exception error)
            {
                if (!IsRegistryError(error))
                    throw;
                Enabled = null;
            }
        }

        public bool Toggle()
        {
            try
            {
                Enabled = Read();
                using (RegistryKey settings = Registry.CurrentUser.CreateSubKey(SettingsKey))
                    settings.SetValue(Configured, 1, RegistryValueKind.DWord);
                bool updated = Write(!Enabled.Value);
                Enabled = Read();
                return updated;
            }
            catch (Exception error)
            {
                if (!IsRegistryError(error))
                    throw;
                return false;
            }
        }

        private static bool Read()
        {
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                return run != null && run.GetValue(EntryName) is string;
        }

        private bool Write(bool enabled)
        {
            // Windows limits a Run command to MAX_PATH characters.
            if (enabled && command.Length > 260)
                return false;
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    run.SetValue(EntryName, command, RegistryValueKind.String);
                else
                    run.DeleteValue(EntryName, false);
            }
            return true;
        }

        private static bool IsRegistryError(Exception error)
        {
            return error is UnauthorizedAccessException || error is SecurityException || error is IOException;
        }
    }
}
