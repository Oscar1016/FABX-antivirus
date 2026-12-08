using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Fabx.Core.Network
{
    /// <summary>
    /// Network quarantine with Windows Firewall rules (COM: HNetCfg.FwPolicy2). Only rules of its own
    /// group are ever read, created or removed; the firewall itself is never turned on or off.
    /// Needs administrator rights.
    /// </summary>
    public sealed class WindowsFirewallQuarantine : INetworkQuarantine
    {
        public const string DefaultGroup = "FABX";
        public const string TestGroupPrefix = "FABX-Test-";

        private const int DirectionOut = 2;
        private const int ActionBlock = 0;
        private const int AllProfiles = 0x7FFFFFFF;
        private const int AnyProtocol = 256;
        private const int ModifyStateGroupPolicyOverride = 1;

        private readonly string _group;
        private readonly object _gate = new();
        private HashSet<string> _missingBefore = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="group">"FABX", or "FABX-Test-…" for tests: any other group would mean touching rules that are not FABX's.</param>
        public WindowsFirewallQuarantine(string group = DefaultGroup)
        {
            if (!IsOwnGroup(group)) throw new ArgumentException($"El grupo de reglas debe ser {DefaultGroup} o empezar por {TestGroupPrefix}", nameof(group));
            _group = group;
        }

        public static bool IsOwnGroup(string? group) =>
            string.Equals(group, DefaultGroup, StringComparison.Ordinal)
            || (group is not null && group.Length > TestGroupPrefix.Length && group.StartsWith(TestGroupPrefix, StringComparison.Ordinal));

        public bool IsEnforcing()
        {
            try
            {
                dynamic policy = NewPolicy();
                int active = policy.CurrentProfileTypes;
                foreach (var profile in new[] { 1, 2, 4 })   // domain, private, public
                    if ((active & profile) != 0 && !(bool)policy.FirewallEnabled[profile]) return false;
                return (int)policy.LocalPolicyModifyState != ModifyStateGroupPolicyOverride;
            }
            catch (Exception e) when (IsComProblem(e)) { return false; }
        }

        public bool Block(string imagePath, string sha256)
        {
            if (string.IsNullOrWhiteSpace(imagePath)) return false;
            lock (_gate)
            {
                try
                {
                    dynamic policy = NewPolicy();
                    var name = RuleName(imagePath);
                    // Looked up by its name, not by reading every rule on the machine: the program waits frozen meanwhile.
                    if (OwnRuleNamed((object)policy, name, imagePath) is { } existing) { existing.Enabled = true; return true; }
                    dynamic newRule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", true)!)!;
                    newRule.Name = name;
                    newRule.Description = $"{sha256} {imagePath}";
                    newRule.Grouping = _group;
                    newRule.ApplicationName = imagePath;
                    newRule.Direction = DirectionOut;
                    newRule.Action = ActionBlock;
                    newRule.Profiles = AllProfiles;
                    newRule.Protocol = AnyProtocol;
                    newRule.Enabled = true;
                    policy.Rules.Add(newRule);
                    return true;
                }
                catch (Exception e) when (IsComProblem(e)) { return false; }
            }
        }

        public bool Unblock(string imagePath)
        {
            lock (_gate)
            {
                try { return Remove(r => SamePath((string)r.ApplicationName, imagePath)) > 0; }
                catch (Exception e) when (IsComProblem(e)) { return false; }
            }
        }

        public IReadOnlyList<string> BlockedPaths()
        {
            lock (_gate)
            {
                try { return OwnRules(NewPolicy()).Select(r => Expand((string)r.ApplicationName)).ToList(); }
                catch (Exception e) when (IsComProblem(e)) { return Array.Empty<string>(); }
            }
        }

        public int RemoveOrphans(Func<string, bool>? stillInUse = null)
        {
            lock (_gate)
            {
                try
                {
                    var missingNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var removed = Remove(r =>
                    {
                        var path = Expand((string)r.ApplicationName);
                        if (File.Exists(path) || stillInUse?.Invoke(path) == true) return false;
                        missingNow.Add(path);
                        return _missingBefore.Contains(path);
                    });
                    _missingBefore = missingNow;
                    return removed;
                }
                catch (Exception e) when (IsComProblem(e)) { return 0; }
            }
        }

        public int RemoveAll()
        {
            lock (_gate)
            {
                try { return Remove(_ => true); }
                catch (Exception e) when (IsComProblem(e)) { return 0; }
            }
        }

        private int Remove(Func<dynamic, bool> which)
        {
            dynamic policy = NewPolicy();
            var names = new List<string>();
            foreach (var rule in OwnRules((object)policy))
                if (which(rule)) names.Add((string)rule.Name);
            // Names are unique per program and group (see RuleName), and only names from our own group are removed.
            foreach (var name in names) policy.Rules.Remove(name);
            return names.Count;
        }

        /// <summary>This group's rule with this name for this program, or null (Item fails with "not found" when no rule has the name).</summary>
        private dynamic? OwnRuleNamed(object policyObject, string name, string imagePath)
        {
            dynamic policy = policyObject;
            dynamic rule;
            try { rule = policy.Rules.Item(name); }
            catch (FileNotFoundException) { return null; }
            return string.Equals((string)rule.Grouping, _group, StringComparison.Ordinal) && SamePath((string)rule.ApplicationName, imagePath) ? rule : null;
        }

        private List<dynamic> OwnRules(object policyObject)
        {
            var rules = new List<dynamic>();
            dynamic policy = policyObject;
            foreach (dynamic rule in (IEnumerable)policy.Rules)
                if (string.Equals((string)rule.Grouping, _group, StringComparison.Ordinal)) rules.Add(rule);
            return rules;
        }

        /// <summary>
        /// "FABX: sin internet - x.exe [1a2b3c4d]": rules are found and removed by name, so two programs with the
        /// same file name in different folders, or the same program in two groups (a test's and FABX's), need
        /// different names.
        /// </summary>
        internal string RuleName(string imagePath)
        {
            using var sha = SHA256.Create();
            var key = _group == DefaultGroup ? imagePath.ToUpperInvariant() : _group + "|" + imagePath.ToUpperInvariant();
            var id = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(key)).Take(4).Select(b => b.ToString("x2")));
            return $"FABX: sin internet - {Path.GetFileName(imagePath)} [{id}]";
        }

        private static object NewPolicy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;

        private static string Expand(string? path) => Environment.ExpandEnvironmentVariables(path ?? "");

        private static bool SamePath(string? a, string b) =>
            string.Equals(Expand(a), b, StringComparison.OrdinalIgnoreCase);

        // COMException (firewall service stopped), UnauthorizedAccessException (not elevated), and the
        // binder's errors if a rule lacks a property: none of them may stop the protection.
        private static bool IsComProblem(Exception e) =>
            e is COMException or UnauthorizedAccessException or InvalidCastException or ArgumentException
              or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidOperationException;
    }
}
