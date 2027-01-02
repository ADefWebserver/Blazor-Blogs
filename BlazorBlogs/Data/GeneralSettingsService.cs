using System;
using BlazorBlogs.Data.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Data
{
    public class GeneralSettingsService
    {
        private readonly BlazorBlogsContext _context;

        public GeneralSettingsService(BlazorBlogsContext context)
        {
            _context = context;
        }

        #region public async Task<GeneralSettings> GetGeneralSettingsAsync()
        public async Task<GeneralSettings> GetGeneralSettingsAsync()
        {
            var settings = (await _context.Settings.AsNoTracking().ToListAsync())
                .ToDictionary(x => x.SettingName, x => x.SettingValue ?? "", StringComparer.OrdinalIgnoreCase);

            string Get(string name, string fallback = "") =>
                settings.TryGetValue(name, out var value) ? value : fallback;
            bool GetBoolean(string name, bool fallback = false) =>
                bool.TryParse(Get(name), out var value) ? value : fallback;

            return new GeneralSettings
            {
                SMTPServer = Get("SMTPServer"),
                SMTPAuthendication = Get("SMTPAuthendication"),
                SMTPSecure = GetBoolean("SMTPSecure"),
                SMTPUserName = Get("SMTPUserName"),
                SMTPPassword = Get("SMTPPassword"),
                SMTPFromEmail = Get("SMTPFromEmail"),
                AllowRegistration = GetBoolean("AllowRegistration"),
                VerifiedRegistration = GetBoolean("VerifiedRegistration"),
                ApplicationName = Get("ApplicationName"),
                ApplicationLogo = Get("ApplicationLogo"),
                ApplicationHeader = Get("ApplicationHeader"),
                ApplicationHeaderEnabled = GetBoolean("ApplicationHeaderEnabled", true),
                ApplicationHeaderEditorMode = Get("ApplicationHeaderEditorMode", string.IsNullOrWhiteSpace(Get("ApplicationHeader")) ? "Rich" : "Raw"),
                SiteBaseUrl = Get("SiteBaseUrl"),
                GoogleSiteSearchEnabled = GetBoolean("GoogleSiteSearchEnabled"),
                NewsletterEnabled = GetBoolean("NewsletterEnabled", true),
                ThemeAccentColor = Get("ThemeAccentColor", ThemeDefaults.AccentColor),
                DisqusEnabled = Get("DisqusEnabled"),
                DisqusShortName = Get("DisqusShortName"),
                GoogleTrackingID = Get("GoogleTrackingID"),
                VersionNumber = Get("VersionNumber")
            };
        }
        #endregion

        public async Task<string> GetSettingAsync(string settingName, string defaultValue = "")
        {
            var value = await _context.Settings
                .AsNoTracking()
                .Where(x => x.SettingName == settingName)
                .Select(x => x.SettingValue)
                .FirstOrDefaultAsync();

            return value ?? defaultValue;
        }

        public async Task SetSettingAsync(string settingName, string value)
        {
            var setting = await _context.Settings
                .FirstOrDefaultAsync(x => x.SettingName == settingName);

            if (setting is null)
            {
                setting = new Settings { SettingName = settingName };
                _context.Settings.Add(setting);
            }

            setting.SettingValue = value ?? "";
            await _context.SaveChangesAsync();
        }

        #region UpdateVersionNumber
        public Task<bool> UpdateVersionNumberNameAsync(string VersionNumber)
        {
            var resuts = from Settings in _context.Settings
                         where Settings.SettingName == "VersionNumber"
                         select Settings;

            resuts.FirstOrDefault().SettingValue = Convert.ToString(VersionNumber);
            _context.SaveChanges();

            return Task.FromResult(true);
        }
        #endregion
    }
}
