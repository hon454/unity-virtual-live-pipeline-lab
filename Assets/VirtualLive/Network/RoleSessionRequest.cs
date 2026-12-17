using System;
using System.IO;
using UnityEngine;

namespace VirtualLive.Network
{
    /// <summary>The part a client plays in a role session (ARCHITECTURE.md "역할 세션").</summary>
    public enum SessionRole
    {
        /// <summary>No role session: the stage runs as it does without the network.</summary>
        None,

        /// <summary>Motion operator: runs the input and cleanup, and streams the applied poses.</summary>
        Operator,

        /// <summary>Camera director: opens no input and dances to the operator's poses.</summary>
        Director,
    }

    /// <summary>
    /// Which role a client plays and which shared session it joins. Comes from the command line
    /// (<c>--role operator|director --session NAME</c>, a player build) or from the launcher's
    /// request file (<see cref="FileName"/> under the project's Logs, the editor). Pure C#: the
    /// Fusion side reads it, and it is tested without the SDK.
    /// </summary>
    public readonly struct RoleSessionRequest
    {
        public const string FileName = "demo-role.json";
        public const string RoleArgument = "--role";
        public const string SessionArgument = "--session";
        public const string OperatorName = "operator";
        public const string DirectorName = "director";

        /// <summary>Session names are 1 to this many printable ASCII characters.</summary>
        public const int MaxSessionNameLength = 64;

        public readonly SessionRole Role;
        public readonly string SessionName;

        /// <summary>Where the request came from ("command line" or the file path), for logs.</summary>
        public readonly string From;

        public RoleSessionRequest(SessionRole role, string sessionName, string from)
        {
            Role = role;
            SessionName = sessionName;
            From = from;
        }

        public override string ToString() => $"{RoleName(Role)} in session '{SessionName}' (from {From})";

        public static string RoleName(SessionRole role) => role switch
        {
            SessionRole.Operator => OperatorName,
            SessionRole.Director => DirectorName,
            _ => "none",
        };

        public static bool TryParseRole(string text, out SessionRole role)
        {
            role = SessionRole.None;
            if (string.Equals(text, OperatorName, StringComparison.OrdinalIgnoreCase)) role = SessionRole.Operator;
            else if (string.Equals(text, DirectorName, StringComparison.OrdinalIgnoreCase)) role = SessionRole.Director;
            return role != SessionRole.None;
        }

        public static bool IsValidSessionName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxSessionNameLength) return false;
            foreach (var c in name)
                if (c < 0x21 || c > 0x7E) return false;
            return true;
        }

        /// <summary>
        /// Reads the request: the command line first, then the request file. Returns false when
        /// there is none or it is wrong; <paramref name="problem"/> is then null for "none" and a
        /// one-line warning for a wrong request. Never throws.
        /// </summary>
        public static bool TryResolve(string[] commandLine, string requestFilePath, out RoleSessionRequest request, out string problem)
        {
            if (TryParseArguments(commandLine, out request, out problem)) return true;
            if (problem != null) return false;
            return TryReadFile(requestFilePath, out request, out problem);
        }

        /// <summary>
        /// Parses <c>--role R --session S</c> (also <c>--role=R</c>). No <c>--role</c> is no request
        /// (false, problem null). An unknown role or a missing or invalid session is a problem.
        /// </summary>
        public static bool TryParseArguments(string[] args, out RoleSessionRequest request, out string problem)
        {
            request = default;
            problem = null;
            if (args == null) return false;
            string role = null, session = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (TryValue(args, ref i, RoleArgument, out var value)) role = value;
                else if (TryValue(args, ref i, SessionArgument, out value)) session = value;
            }
            if (role == null) return false;
            return TryMake(role, session, "command line", out request, out problem);
        }

        /// <summary>Reads <c>{"role": "...", "session": "..."}</c>. A missing file is no request.</summary>
        public static bool TryReadFile(string path, out RoleSessionRequest request, out string problem)
        {
            request = default;
            problem = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception e)
            {
                problem = $"[RoleSession] cannot read {path}: {e.Message}; running without a role session";
                return false;
            }
            return TryParseJson(json, path, out request, out problem);
        }

        public static bool TryParseJson(string json, string from, out RoleSessionRequest request, out string problem)
        {
            request = default;
            problem = null;
            FileRequest parsed;
            try
            {
                parsed = JsonUtility.FromJson<FileRequest>(json);
            }
            catch (Exception e)
            {
                problem = $"[RoleSession] cannot parse {from}: {e.Message}; running without a role session";
                return false;
            }
            if (parsed == null || string.IsNullOrEmpty(parsed.role))
            {
                problem = $"[RoleSession] {from} names no role; running without a role session";
                return false;
            }
            return TryMake(parsed.role, parsed.session, from, out request, out problem);
        }

        static bool TryMake(string role, string session, string from, out RoleSessionRequest request, out string problem)
        {
            request = default;
            problem = null;
            if (!TryParseRole(role, out var parsedRole))
            {
                problem = $"[RoleSession] unknown role '{role}' (from {from}); use {OperatorName} or {DirectorName}. Running without a role session";
                return false;
            }
            if (!IsValidSessionName(session))
            {
                problem = $"[RoleSession] {RoleName(parsedRole)} needs a session name of 1-{MaxSessionNameLength} printable ASCII characters " +
                          $"without spaces (from {from}); running without a role session";
                return false;
            }
            request = new RoleSessionRequest(parsedRole, session, from);
            return true;
        }

        static bool TryValue(string[] args, ref int i, string name, out string value)
        {
            value = null;
            var arg = args[i];
            if (arg == null) return false;
            if (arg == name)
            {
                value = i + 1 < args.Length ? args[++i] : "";
                return true;
            }
            if (arg.StartsWith(name + "=", StringComparison.Ordinal))
            {
                value = arg.Substring(name.Length + 1);
                return true;
            }
            return false;
        }

        [Serializable]
        sealed class FileRequest
        {
            public string role = "";
            public string session = "";
        }
    }
}
