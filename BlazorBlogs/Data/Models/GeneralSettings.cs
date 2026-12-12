using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace BlazorBlogs.Data.Models
{
    public class GeneralSettings
    {
        public string SMTPServer { get; set; }
        public string SMTPAuthendication { get; set; }
        public bool SMTPSecure { get; set; }
        public string SMTPUserName { get; set; }
        public string SMTPPassword { get; set; }
        public string SMTPFromEmail { get; set; }
        public bool AllowRegistration { get; set; }
        public bool VerifiedRegistration { get; set; }
        public string ApplicationName { get; set; }
        public string ApplicationLogo { get; set; }
        public string ApplicationHeader { get; set; }
        public bool ApplicationHeaderEnabled { get; set; } = true;
        public string ApplicationHeaderEditorMode { get; set; } = "Rich";
        public string SiteBaseUrl { get; set; } = "";
        public bool GoogleSiteSearchEnabled { get; set; }
        public bool NewsletterEnabled { get; set; } = true;
        public string ThemeAccentColor { get; set; } = ThemeDefaults.AccentColor;
        public string DisqusEnabled { get; set; }
        public string DisqusShortName { get; set; }
        public string VersionNumber { get; set; }
        public string GoogleTrackingID { get; set; }
    }
}
