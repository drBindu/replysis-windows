using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace InterviewCopilot
{
    /// <summary>
    /// Which output device the interviewer's voice is on. Windows lets each app play on its own device: Zoom or Teams set
    /// to a headset, or Windows' separate "default communication device", plays somewhere other than the default the app
    /// used to listen to, and the interviewer went unheard (proved on 2026-11-29 with questions played on the laptop
    /// speakers while the default was another device: none were heard). The meeting app's own audio session says where it
    /// plays, so the app listens there.
    /// </summary>
    internal static class MeetingAudio
    {
        /// <param name="MeetingActive">a meeting app or a browser has an active sound session on the device</param>
        /// <param name="AppActive">a dedicated meeting app (not a browser) has one</param>
        internal sealed record RenderDevice(string Id, string Name, bool IsDefault, bool MeetingActive, float MeetingPeak, bool AppActive = false);

        // Apps an interview is held in.
        private static readonly string[] MeetingApps =
        {
            "zoom", "ms-teams", "teams", "msteams", "webex", "webexmta", "ciscowebexstart", "atmgr", "ciscocollabhost",
            "slack", "discord", "skype", "lync", "ringcentral", "bluejeans", "gotomeeting", "g2mcomm", "whatsapp", "telegram",
        };

        // Browsers count too (Google Meet, Teams on the web, hiring platforms), but below a meeting app: a browser plays
        // anything, and with Zoom on a headset a video in a browser on the speakers kept the capture on the speakers
        // (independent review, 2026-11-29).
        private static readonly string[] Browsers =
        {
            "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "vivaldi", "arc",
        };

        internal static bool IsMeetingProcess(string? processName) => IsMeetingApp(processName) || IsBrowser(processName);

        internal static bool IsBrowser(string? processName)
        {
            string p = (processName ?? "").Trim();
            return p.Length > 0 && Browsers.Any(b => p.Equals(b, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsMeetingApp(string? processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            string p = processName.Trim();
            foreach (string app in MeetingApps)
                if (p.Equals(app, StringComparison.OrdinalIgnoreCase)) return true;
#if DEBUG
            // Developer builds only: a test plays questions from PowerShell to stand in for a meeting app.
            string extra = Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_MEETING_PROCS") ?? "";
            foreach (string app in extra.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (p.Equals(app, StringComparison.OrdinalIgnoreCase)) return true;
#endif
            return false;
        }

        private static readonly Dictionary<int, string> Names = new();

        internal static string ProcessName(int pid)
        {
            if (pid <= 0) return "";
            lock (Names)
            {
                if (Names.TryGetValue(pid, out string? n)) return n;
                if (Names.Count > 500) Names.Clear();
                try { using var p = Process.GetProcessById(pid); n = p.ProcessName; }
                catch { n = ""; }
                Names[pid] = n;
                return n;
            }
        }

        /// <summary>
        /// The device to listen to, or null for the Windows default. Stays on the current device while the meeting plays
        /// there (no hopping between two devices a browser happens to use); else the default if the meeting plays on it;
        /// else the meeting device that is loudest right now, then by name so the choice is stable.
        /// </summary>
        internal static string? ChooseLoopback(string currentId, IReadOnlyList<RenderDevice> devices)
        {
            // A meeting app outranks a browser: only when no meeting app plays anywhere do browser sessions count.
            var meeting = devices.Where(d => d.AppActive).ToList();
            if (meeting.Count == 0) meeting = devices.Where(d => d.MeetingActive).ToList();
            if (meeting.Count == 0) return null;
            if (meeting.Any(d => d.Id == currentId)) return currentId;
            var def = meeting.FirstOrDefault(d => d.IsDefault);
            if (def != null) return def.Id;
            return meeting.OrderByDescending(d => d.MeetingPeak).ThenBy(d => d.Name, StringComparer.Ordinal).First().Id;
        }
    }
}
