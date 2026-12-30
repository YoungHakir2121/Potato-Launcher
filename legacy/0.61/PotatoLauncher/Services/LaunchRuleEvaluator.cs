using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PotatoLauncher.Services
{
    /// <summary>Evaluates Mojang OS and feature rules for the current offline Windows client.</summary>
    public static class LaunchRuleEvaluator
    {
        private static readonly IDictionary<string, bool> DefaultFeatures =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                { "is_demo_user", false },
                { "has_custom_resolution", false },
                { "has_quick_plays_support", false },
                { "is_quick_play_singleplayer", false },
                { "is_quick_play_multiplayer", false },
                { "is_quick_play_realms", false }
            };

        public static bool IsAllowed(Dictionary<string, object> item, bool evaluateFeatures)
        {
            string osName = "windows";
            string osArch = Environment.Is64BitOperatingSystem ? "x86_64" : "x86";
            string osVersion = Environment.OSVersion.Version.ToString();
            return IsAllowed(item, osName, osArch, osVersion, DefaultFeatures, evaluateFeatures);
        }

        // Public overload keeps rule evaluation deterministic and independently testable.
        public static bool IsAllowed(
            Dictionary<string, object> item,
            string osName,
            string osArch,
            string osVersion,
            IDictionary<string, bool> featureValues,
            bool evaluateFeatures)
        {
            object rawRules;
            if (item == null || !item.TryGetValue("rules", out rawRules))
                return true;
            if (rawRules == null)
                return false;

            IList rules = rawRules as IList;
            if (rules == null)
                return false;
            if (rules.Count == 0) return true;

            bool allowed = false;
            foreach (object rawRule in rules)
            {
                var rule = rawRule as Dictionary<string, object>;
                if (rule == null) continue;

                bool matches = true;
                var os = GetObject(rule, "os");
                string requiredName = GetString(os, "name");
                if (!string.IsNullOrEmpty(requiredName) &&
                    !string.Equals(requiredName, osName, StringComparison.OrdinalIgnoreCase))
                    matches = false;

                string requiredArch = GetString(os, "arch");
                if (matches && !string.IsNullOrEmpty(requiredArch))
                {
                    try { matches = Regex.IsMatch(osArch ?? "", requiredArch); }
                    catch (ArgumentException) { matches = false; }
                }

                string requiredVersion = GetString(os, "version");
                if (matches && !string.IsNullOrEmpty(requiredVersion))
                {
                    try { matches = Regex.IsMatch(osVersion ?? "", requiredVersion); }
                    catch (ArgumentException) { matches = false; }
                }

                var requiredFeatures = GetObject(rule, "features");
                if (matches && evaluateFeatures && requiredFeatures != null)
                {
                    foreach (var feature in requiredFeatures)
                    {
                        if (!(feature.Value is bool))
                        {
                            matches = false;
                            break;
                        }

                        bool actual;
                        // Unsupported launcher features are false in an offline session.
                        if (featureValues == null || !featureValues.TryGetValue(feature.Key, out actual))
                            actual = false;

                        if (actual != (bool)feature.Value)
                        {
                            matches = false;
                            break;
                        }
                    }
                }

                // Mojang rules are ordered; the last matching rule determines the result.
                if (matches)
                    allowed = string.Equals(GetString(rule, "action"), "allow", StringComparison.OrdinalIgnoreCase);
            }
            return allowed;
        }

        private static Dictionary<string, object> GetObject(Dictionary<string, object> source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value)
                ? value as Dictionary<string, object>
                : null;
        }

        private static string GetString(Dictionary<string, object> source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value)
                : "";
        }
    }
}
