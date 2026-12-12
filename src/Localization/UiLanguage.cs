using System;
using System.Globalization;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace ShortcutArrow
{
    internal static class UiLanguage
    {
        private const string Key = @"HKEY_CURRENT_USER\Software\ShortcutArrowTool";
        private const string ValueName = "Language";
        internal const string SystemDefault = "auto";

        /// <summary>读取当前用户的语言选择，缺失、无效或无法读取时跟随系统。</summary>
        internal static string ReadPreference()
        {
            try
            {
                string saved = Registry.GetValue(Key, ValueName, null) as string;
                if (saved == "zh" || saved == "en") return saved;
            }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (IOException) { }
            return SystemDefault;
        }

        /// <summary>保存当前用户的语言选择，以便下次启动时使用。</summary>
        internal static bool TrySavePreference(string selection)
        {
            try
            {
                Registry.SetValue(Key, ValueName, selection, RegistryValueKind.String);
                return true;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
            catch (IOException) { return false; }
        }

        /// <summary>优先使用手动选择，跟随系统时以 Windows 显示语言为准。</summary>
        internal static bool UseChinese(string selection)
        {
            return selection == "zh" || (selection == SystemDefault && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh");
        }
    }
}
