using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Gw2SmartLaunch {
    static class Program {
        private const string DefaultCdnUrl = "http://assetcdn.101.arenanetworks.com/latest64/101";
        private const string DefaultLaunchArgs = "-provider Portal -shareArchive";

        private static string _launcherDir;
        private static string _gw2Exe;
        private static string _gw2Dir;
        private static string _gw2Dat;
        private static string _crashDmp;
        private static string _statePath;
        private static string _logPath;
        private static string _iniPath;

        private class Config {
            public string LaunchArgs = DefaultLaunchArgs;
            public string PatchArgs = "";
            public string Gw2Path = "";
            public string CdnUrl = DefaultCdnUrl;
            public bool ShowErrorPopups = true;
        }

        private class RemoteInfo {
            public string RawLine;
            public int BuildId;
            public int ExeFileId;
            public long ExeSize;
            public int ManifestFileId;
            public long ManifestSize;
        }

        private class StateInfo {
            public string RawLine;
            public int BuildId;
            public int ExeFileId;
            public long ExeSize;
            public int ManifestFileId;
            public string ExeLastWriteTimeUtc;
        }

        private static void WriteLog(string message, string level = "INFO") {
            try {
                if (string.IsNullOrEmpty(_logPath)) return;
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}\r\n", DateTime.Now, level, message);
                File.AppendAllText(_logPath, line, Encoding.UTF8);
            } catch { }
        }

        private static void TrimLog() {
            try {
                FileInfo fi = new FileInfo(_logPath);
                if (fi.Exists && fi.Length > 204800) {
                    string[] lines = File.ReadAllLines(_logPath, Encoding.UTF8);
                    if (lines.Length > 200) {
                        string[] tail = new string[200];
                        Array.Copy(lines, lines.Length - 200, tail, 0, 200);
                        File.WriteAllLines(_logPath, tail, Encoding.UTF8);
                    }
                }
            } catch { }
        }

        private static Config LoadConfig(string iniPath) {
            Config cfg = new Config();
            if (!File.Exists(iniPath)) return cfg;

            try {
                string[] lines = File.ReadAllLines(iniPath, Encoding.UTF8);
                foreach (string rawLine in lines) {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("[")) {
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (string.Equals(key, "LaunchArgs", StringComparison.OrdinalIgnoreCase)) {
                        if (val.Length > 0) cfg.LaunchArgs = val;
                    } else if (string.Equals(key, "PatchArgs", StringComparison.OrdinalIgnoreCase)) {
                        cfg.PatchArgs = val;
                    } else if (string.Equals(key, "Gw2Path", StringComparison.OrdinalIgnoreCase)) {
                        cfg.Gw2Path = val.Trim('"');
                    } else if (string.Equals(key, "CdnUrl", StringComparison.OrdinalIgnoreCase)) {
                        if (val.Length > 0) cfg.CdnUrl = val;
                    } else if (string.Equals(key, "ShowErrorPopups", StringComparison.OrdinalIgnoreCase)) {
                        bool parsed;
                        if (bool.TryParse(val, out parsed)) cfg.ShowErrorPopups = parsed;
                    }
                }
            } catch (Exception ex) {
                WriteLog("Failed to read INI config: " + ex.Message, "WARN");
            }
            return cfg;
        }

        private static List<string> TokenizeArgs(string argLine) {
            List<string> tokens = new List<string>();
            if (string.IsNullOrEmpty(argLine)) return tokens;

            StringBuilder current = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < argLine.Length; i++) {
                char c = argLine[i];
                if (c == '"') {
                    inQuotes = !inQuotes;
                    current.Append(c);
                } else if (char.IsWhiteSpace(c) && !inQuotes) {
                    if (current.Length > 0) {
                        tokens.Add(current.ToString());
                        current.Length = 0;
                    }
                } else {
                    current.Append(c);
                }
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            return tokens;
        }

        private static string DerivePatchArgs(string launchArgs) {
            List<string> tokens = TokenizeArgs(launchArgs);
            List<string> filtered = new List<string>();
            bool hasImage = false;

            foreach (string t in tokens) {
                if (string.Equals(t, "-shareArchive", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t, "-autologin", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                if (string.Equals(t, "-image", StringComparison.OrdinalIgnoreCase)) {
                    hasImage = true;
                }
                filtered.Add(t);
            }

            if (!hasImage) {
                filtered.Add("-image");
            }
            return string.Join(" ", filtered.ToArray());
        }

        private static RemoteInfo GetRemoteBuildInfo(string url, int timeoutMs = 5000) {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.CachePolicy = new System.Net.Cache.HttpRequestCachePolicy(System.Net.Cache.HttpRequestCacheLevel.NoCacheNoStore);

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader reader = new StreamReader(resp.GetResponseStream(), Encoding.ASCII)) {
                string raw = reader.ReadToEnd().Trim();
                string[] parts = Regex.Split(raw, @"\s+");
                if (parts.Length < 5) throw new Exception("Unexpected assetcdn response: '" + raw + "'");
                return new RemoteInfo {
                    RawLine = raw,
                    BuildId = int.Parse(parts[0]),
                    ExeFileId = int.Parse(parts[1]),
                    ExeSize = long.Parse(parts[2]),
                    ManifestFileId = int.Parse(parts[3]),
                    ManifestSize = long.Parse(parts[4])
                };
            }
        }

        private static bool TestExeContainsBuildId(string exePath, int buildId) {
            try {
                byte[] data = File.ReadAllBytes(exePath);
                byte[] idBytes = BitConverter.GetBytes(buildId);
                byte[] pattern = new byte[] { 0xB8, idBytes[0], idBytes[1], idBytes[2], idBytes[3], 0xC3 };
                int max = data.Length - pattern.Length;
                for (int i = 0; i <= max; i++) {
                    if (data[i] == pattern[0] &&
                        data[i + 1] == pattern[1] &&
                        data[i + 2] == pattern[2] &&
                        data[i + 3] == pattern[3] &&
                        data[i + 4] == pattern[4] &&
                        data[i + 5] == pattern[5]) {
                        return true;
                    }
                }
            } catch { }
            return false;
        }

        private static StateInfo ReadSavedState() {
            if (!File.Exists(_statePath)) return null;
            try {
                string json = File.ReadAllText(_statePath, Encoding.UTF8);
                StateInfo state = new StateInfo();
                Match m = Regex.Match(json, "\"RawLine\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success) state.RawLine = m.Groups[1].Value;
                m = Regex.Match(json, "\"BuildId\"\\s*:\\s*(\\d+)");
                if (m.Success) state.BuildId = int.Parse(m.Groups[1].Value);
                m = Regex.Match(json, "\"ExeFileId\"\\s*:\\s*(\\d+)");
                if (m.Success) state.ExeFileId = int.Parse(m.Groups[1].Value);
                m = Regex.Match(json, "\"ExeSize\"\\s*:\\s*(\\d+)");
                if (m.Success) state.ExeSize = long.Parse(m.Groups[1].Value);
                m = Regex.Match(json, "\"ManifestFileId\"\\s*:\\s*(\\d+)");
                if (m.Success) state.ManifestFileId = int.Parse(m.Groups[1].Value);
                m = Regex.Match(json, "\"ExeLastWriteTimeUtc\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success) state.ExeLastWriteTimeUtc = m.Groups[1].Value;
                return state;
            } catch (Exception ex) {
                WriteLog("Could not parse state file: " + ex.Message, "WARN");
                return null;
            }
        }

        private static void SaveState(RemoteInfo remote, FileInfo exeInfo) {
            try {
                string json = string.Format(
                    "{{\r\n  \"RawLine\": \"{0}\",\r\n  \"BuildId\": {1},\r\n  \"ExeFileId\": {2},\r\n  \"ExeSize\": {3},\r\n  \"ManifestFileId\": {4},\r\n  \"ExeLastWriteTimeUtc\": \"{5:o}\",\r\n  \"UpdatedAtUtc\": \"{6:o}\"\r\n}}",
                    remote.RawLine,
                    remote.BuildId,
                    remote.ExeFileId,
                    remote.ExeSize,
                    remote.ManifestFileId,
                    exeInfo.LastWriteTimeUtc,
                    DateTime.UtcNow
                );
                File.WriteAllText(_statePath, json, Encoding.UTF8);
            } catch (Exception ex) {
                WriteLog("Failed to save state: " + ex.Message, "WARN");
            }
        }

        private static void WaitForPatcherCompletion(Process initialProc) {
            if (!initialProc.HasExited) {
                initialProc.WaitForExit();
            }
            // Gw2-64.exe self-restarts when updating its own binary.
            // Require 6 consecutive clean checks (3s) with no Gw2-64 process running.
            int cleanChecks = 0;
            while (cleanChecks < 6) {
                Process[] running = Process.GetProcessesByName("Gw2-64");
                if (running.Length == 0) {
                    cleanChecks++;
                } else {
                    cleanChecks = 0;
                }
                Thread.Sleep(500);
            }
        }

        private static void ShowPopup(bool enabled, string text, MessageBoxIcon icon) {
            if (!enabled) return;
            MessageBox.Show(text, "GW2 Smart Launcher", MessageBoxButtons.OK, icon);
        }

        [STAThread]
        static int Main(string[] args) {
            bool checkOnly = false;
            bool forceUpdate = false;
            bool quiet = false;
            string cliExePath = null;

            _launcherDir = AppDomain.CurrentDomain.BaseDirectory;
            _iniPath = Path.Combine(_launcherDir, "gw2-smart-launch.ini");
            Config cfg = LoadConfig(_iniPath);

            foreach (string rawArg in args) {
                if (string.Equals(rawArg, "-CheckOnly", StringComparison.OrdinalIgnoreCase)) {
                    checkOnly = true;
                } else if (string.Equals(rawArg, "-ForceUpdate", StringComparison.OrdinalIgnoreCase)) {
                    forceUpdate = true;
                } else if (string.Equals(rawArg, "-Quiet", StringComparison.OrdinalIgnoreCase)) {
                    quiet = true;
                } else if (rawArg.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                    string candidate = rawArg.Trim('"');
                    if (File.Exists(candidate)) {
                        cliExePath = candidate;
                    }
                }
            }

            if (!string.IsNullOrEmpty(cfg.Gw2Path) && File.Exists(cfg.Gw2Path)) {
                _gw2Exe = cfg.Gw2Path;
            } else if (!string.IsNullOrEmpty(cliExePath)) {
                _gw2Exe = cliExePath;
            } else {
                _gw2Exe = Path.Combine(_launcherDir, "Gw2-64.exe");
            }

            _gw2Dir = Path.GetDirectoryName(_gw2Exe);
            _gw2Dat = Path.Combine(_gw2Dir, "Gw2.dat");
            _crashDmp = Path.Combine(_gw2Dir, "Crash.dmp");
            _statePath = Path.Combine(_gw2Dir, "gw2-smart-launch.state.json");
            _logPath = Path.Combine(_gw2Dir, "gw2-smart-launch.log");

            string launchArgs = cfg.LaunchArgs;
            string patchArgs = string.IsNullOrEmpty(cfg.PatchArgs)
                ? DerivePatchArgs(launchArgs)
                : cfg.PatchArgs;

            bool showPopups = cfg.ShowErrorPopups && !quiet;

            TrimLog();
            WriteLog(string.Format("=== Launch requested (CheckOnly={0}, ForceUpdate={1}, IniFound={2}) ===",
                checkOnly, forceUpdate, File.Exists(_iniPath)));

            if (!File.Exists(_gw2Exe)) {
                string err = "Gw2-64.exe was not found at:\r\n" + _gw2Exe +
                             "\r\n\r\nPlace gw2-smart-launch.exe inside your Guild Wars 2 folder, use %command% in Steam Launch Options, or set Gw2Path in gw2-smart-launch.ini.";
                WriteLog(err.Replace("\r\n", " "), "ERROR");
                ShowPopup(showPopups, err, MessageBoxIcon.Error);
                return 1;
            }

            RemoteInfo remote = null;
            try {
                remote = GetRemoteBuildInfo(cfg.CdnUrl, 5000);
                WriteLog(string.Format("Remote assetcdn: Build={0}, ExeSize={1}, Manifest={2}",
                    remote.BuildId, remote.ExeSize, remote.ManifestFileId));
            } catch (Exception ex) {
                WriteLog("Failed to reach assetcdn: " + ex.Message + ". Proceeding to direct game launch.", "WARN");
            }

            FileInfo exeInfo = new FileInfo(_gw2Exe);
            StateInfo state = ReadSavedState();
            bool updateRequired = false;

            if (forceUpdate) {
                updateRequired = true;
                WriteLog("ForceUpdate flag set -> update required.");
            } else if (remote != null) {
                bool stateMatches = (state != null) &&
                                    (state.RawLine == remote.RawLine) &&
                                    (exeInfo.Length == remote.ExeSize);

                if (stateMatches && (exeInfo.LastWriteTimeUtc.ToString("o") == state.ExeLastWriteTimeUtc)) {
                    WriteLog(string.Format("Fast-path hit: state.json and Gw2-64.exe match live build {0}.", remote.BuildId));
                    updateRequired = false;
                } else if (stateMatches) {
                    if (TestExeContainsBuildId(_gw2Exe, remote.BuildId)) {
                        WriteLog(string.Format("Gw2-64.exe timestamp changed, but binary matches build {0}. Refreshing state.", remote.BuildId));
                        if (!checkOnly) SaveState(remote, exeInfo);
                        updateRequired = false;
                    } else {
                        WriteLog(string.Format("Gw2-64.exe does not match live build {0} -> update required.", remote.BuildId));
                        updateRequired = true;
                    }
                } else {
                    bool exeHasRemote = (exeInfo.Length == remote.ExeSize) && TestExeContainsBuildId(_gw2Exe, remote.BuildId);
                    string savedBuild = state != null ? state.BuildId.ToString() : "none";
                    WriteLog(string.Format("State mismatch (savedBuild={0}, remoteBuild={1}, exeSizeMatch={2}, exeHasRemoteBuild={3}) -> update required.",
                        savedBuild, remote.BuildId, (exeInfo.Length == remote.ExeSize), exeHasRemote));
                    updateRequired = true;
                }
            }

            if (checkOnly) {
                string statusMsg = string.Format(
                    "Gw2Exe: {0}\r\nINI Config: {1}\r\nLaunchArgs: {2}\r\nPatchArgs: {3}\r\nRemote Build: {4}\r\nLocal Exe Size: {5}\r\nSaved Build: {6}\r\nUpdate Required: {7}",
                    _gw2Exe,
                    File.Exists(_iniPath) ? _iniPath : "(not found, using defaults)",
                    launchArgs,
                    patchArgs,
                    remote != null ? remote.BuildId.ToString() : "N/A",
                    exeInfo.Length,
                    state != null ? state.BuildId.ToString() : "N/A",
                    updateRequired
                );
                WriteLog("CheckOnly Status -> " + statusMsg.Replace("\r\n", " | "));
                if (!quiet) {
                    MessageBox.Show(statusMsg, "GW2 Smart Launcher - Status", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }

            // Step 1: Patch if needed
            if (updateRequired) {
                Process[] existing = Process.GetProcessesByName("Gw2-64");
                if (existing.Length > 0) {
                    string warn = string.Format(
                        "A Guild Wars 2 update (build {0}) is available, but another Gw2-64.exe process is already running.\r\n\r\nPlease close all running Guild Wars 2 windows before patching.",
                        remote != null ? remote.BuildId.ToString() : "unknown");
                    WriteLog(warn.Replace("\r\n", " "), "WARN");
                    ShowPopup(showPopups, warn, MessageBoxIcon.Warning);
                    return 1;
                }

                DateTime patchStartUtc = DateTime.UtcNow;
                WriteLog("Starting patcher: Gw2-64.exe " + patchArgs);

                ProcessStartInfo patchPsi = new ProcessStartInfo {
                    FileName = _gw2Exe,
                    Arguments = patchArgs,
                    WorkingDirectory = _gw2Dir,
                    UseShellExecute = false
                };
                Process patchProc = Process.Start(patchPsi);
                WaitForPatcherCompletion(patchProc);

                exeInfo.Refresh();
                FileInfo datInfo = File.Exists(_gw2Dat) ? new FileInfo(_gw2Dat) : null;
                FileInfo crashInfo = File.Exists(_crashDmp) ? new FileInfo(_crashDmp) : null;

                bool datModified = (datInfo != null) && (datInfo.LastWriteTimeUtc >= patchStartUtc.AddSeconds(-2));
                bool exeModified = exeInfo.LastWriteTimeUtc >= patchStartUtc.AddSeconds(-2);
                bool freshCrash = (crashInfo != null) && (crashInfo.LastWriteTimeUtc >= patchStartUtc);

                if (remote != null) {
                    bool sizeOk = (exeInfo.Length == remote.ExeSize);
                    bool binaryOk = sizeOk && TestExeContainsBuildId(_gw2Exe, remote.BuildId);

                    if (!freshCrash && (binaryOk || (sizeOk && (exeModified || datModified)))) {
                        SaveState(remote, exeInfo);
                        WriteLog(string.Format("Patching completed successfully (Build={0}, binaryOk={1}, exeModified={2}, datModified={3}).",
                            remote.BuildId, binaryOk, exeModified, datModified));
                    } else {
                        string errMsg = string.Format(
                            "Guild Wars 2 patching did not complete cleanly (freshCrash={0}, sizeOk={1}, binaryOk={2}).\r\n\r\nGame launch was aborted to prevent a -shareArchive crash. Check gw2-smart-launch.log for details.",
                            freshCrash, sizeOk, binaryOk);
                        WriteLog(string.Format("Patching did not complete cleanly (freshCrash={0}, sizeOk={1}, binaryOk={2}, exeModified={3}, datModified={4}). Aborting game launch.",
                            freshCrash, sizeOk, binaryOk, exeModified, datModified), "ERROR");
                        ShowPopup(showPopups, errMsg, MessageBoxIcon.Warning);
                        return 1;
                    }
                } else {
                    WriteLog("Patcher exited (no remote build info to verify against).");
                }
            }

            // Step 2: Launch game with configured arguments
            WriteLog("Launching game: Gw2-64.exe " + launchArgs);
            ProcessStartInfo gamePsi = new ProcessStartInfo {
                FileName = _gw2Exe,
                Arguments = launchArgs,
                WorkingDirectory = _gw2Dir,
                UseShellExecute = false
            };

            Process gameProc = Process.Start(gamePsi);
            gameProc.WaitForExit();
            WriteLog("Game exited with code " + gameProc.ExitCode + ".");
            return gameProc.ExitCode;
        }
    }
}
