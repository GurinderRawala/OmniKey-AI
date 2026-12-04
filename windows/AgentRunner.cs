using System;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniKey.Windows
{
    internal static partial class AgentRunner
    {
        public static bool ContainsAgentDirective(string text) =>
            text.IndexOf("@omniAgent", StringComparison.OrdinalIgnoreCase) >= 0;

        internal static async Task SendMessageAsync(ClientWebSocket ws, AgentMessage msg, CancellationToken ct)
        {
            string json = JsonSerializer.Serialize(msg, JsonOptions);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        }

        internal static async Task<string?> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];
            var sb = new StringBuilder();

            while (true)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                }
                catch (OperationCanceledException) { return null; }
                catch { return null; }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                    return null;
                }

                sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));

                if (result.EndOfMessage)
                    return sb.ToString();
            }
        }

        internal static async Task CloseWebSocketAsync(ClientWebSocket ws, CancellationToken ct)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
            }
            catch { }
        }

        internal static async Task<(string output, int exitCode)> ExecuteShellAsync(
            string script,
            CancellationToken ct,
            Action<Process?>? onProcessChanged = null)
        {
            // Encode the script as Base64 UTF-16LE so that PowerShell -EncodedCommand
            // receives it verbatim — no quoting, escaping, or curly-brace conflicts.
            // Both powershell.exe and pwsh.exe accept this encoding.
            string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

            // Resolve the best available PowerShell (7+ preferred over 5.1),
            // mirroring the macOS resolvedLoginShell() approach.
            string shell = ResolvedPowerShell();

            // Windows caps a process command line (CreateProcess / lpCommandLine) at
            // 32,767 characters. Base64-of-UTF16 inflates the script ~2.67x, so any
            // script beyond ~12K source chars overflows the command line and
            // Process.Start throws Win32 error 206 ("The filename or extension is too
            // long"). For large scripts, write the script to a temp .ps1 file and run
            // it with -File, which has no command-line length limit. Small scripts keep
            // the inline -EncodedCommand path. The temp file is deleted in the finally
            // block below.
            const int MaxEncodedInlineLength = 24000;
            string? tempScriptPath = null;
            string arguments;

            if (encodedScript.Length <= MaxEncodedInlineLength)
            {
                arguments = $"-NonInteractive -EncodedCommand {encodedScript}";
            }
            else
            {
                tempScriptPath = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), $"omnikey-{Guid.NewGuid():N}.ps1");
                // UTF-8 with BOM so Windows PowerShell 5.1 reads non-ASCII correctly.
                System.IO.File.WriteAllText(
                    tempScriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                // -ExecutionPolicy Bypass: running a .ps1 file is subject to execution
                // policy (unlike -EncodedCommand), so bypass it for this child only.
                arguments = $"-NonInteractive -ExecutionPolicy Bypass -File \"{tempScriptPath}\"";
            }

            // Omit -NoProfile so the user's profile scripts run and load PATH
            // modifications and tool configurations (GitHub CLI, git, nvm, etc.).
            // This mirrors the macOS approach of launching with -l (login shell)
            // so that agent commands see the same environment as a normal terminal.
            var psi = new ProcessStartInfo
            {
                FileName               = shell,
                Arguments              = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                // Start in the user's home directory, mirroring the macOS login
                // shell which opens in ~. This ensures relative paths and tools
                // that rely on HOME/USERPROFILE work as expected.
                WorkingDirectory       = Environment.GetFolderPath(
                                             Environment.SpecialFolder.UserProfile),
            };

            // Build the child environment by layering machine-level vars (HKLM)
            // then user-level vars (HKCU), mirroring what macOS's -l (login shell)
            // flag does by sourcing /etc/profile then ~/.bash_profile / ~/.zshrc.
            // This ensures agent commands see PATH entries added by installers,
            // Scoop, nvm, pyenv, conda, etc. even if they were installed after
            // OmniKey started and therefore aren't in our current process environment.
            ApplyUserEnvironment(psi);

            Console.WriteLine($"[AgentRunner] About to run PowerShell command. " +
                              $"Script length: {script.Length}, encoded length: {encodedScript.Length}");
            Console.WriteLine($"[AgentRunner] Using shell: {shell}");

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

            var outputSb = new StringBuilder();

            process.OutputDataReceived += (_, e) => { if (e.Data != null) outputSb.AppendLine(e.Data); };
            process.ErrorDataReceived  += (_, e) => { if (e.Data != null) outputSb.AppendLine(e.Data); };

            process.Start();
            onProcessChanged?.Invoke(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Register cancellation to kill the process
            using var reg = ct.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch { }
            });

            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                onProcessChanged?.Invoke(null);

                if (tempScriptPath != null)
                {
                    try { System.IO.File.Delete(tempScriptPath); }
                    catch { }
                }
            }

            return (outputSb.ToString(), process.ExitCode);
        }

        /// Returns the path to the best available PowerShell executable.
        /// Prefers PowerShell 7+ (pwsh.exe) over Windows PowerShell 5.1 (powershell.exe),
        /// analogous to macOS resolvedLoginShell() which prefers the user's configured
        /// shell over a bare /bin/sh fallback.
        private static string ResolvedPowerShell()
        {
            // Check known absolute install paths for PowerShell 7+.
            var knownPaths = new[]
            {
                @"C:\Program Files\PowerShell\7\pwsh.exe",
                @"C:\Program Files\PowerShell\7-preview\pwsh.exe",
            };

            foreach (var path in knownPaths)
            {
                if (System.IO.File.Exists(path))
                    return path;
            }

            // Check if pwsh.exe is on PATH using where.exe (available since Vista).
            try
            {
                using var probe = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName               = "where.exe",
                        Arguments              = "pwsh.exe",
                        UseShellExecute        = false,
                        CreateNoWindow         = true,
                        RedirectStandardOutput = true,
                    }
                };
                probe.Start();
                string found = probe.StandardOutput.ReadLine() ?? "";
                probe.WaitForExit();
                if (probe.ExitCode == 0 && !string.IsNullOrWhiteSpace(found))
                    return found.Trim();
            }
            catch { }

            // Windows PowerShell 5.1 — always present on modern Windows.
            return "powershell.exe";
        }

        /// Populate psi.Environment with the full user logon environment by
        /// layering machine-level then user-level variables from the Windows
        /// registry — the same two sources Windows merges during an interactive
        /// logon session. Mirrors the macOS -l (login shell) flag that sources
        /// /etc/profile then the user's shell rc files so that PATH entries added
        /// by Scoop, winget, nvm, conda, etc. are visible to spawned commands.
        private static void ApplyUserEnvironment(ProcessStartInfo psi)
        {
            // Layer 1 — machine-wide variables (equivalent to /etc/environment).
            foreach (System.Collections.DictionaryEntry kv in
                     Environment.GetEnvironmentVariables(EnvironmentVariableTarget.Machine))
            {
                if (kv.Key is not string key || kv.Value?.ToString() is not string val)
                    continue;
                psi.Environment[key] = Environment.ExpandEnvironmentVariables(val);
            }

            // Layer 2 — user-level variables (HKCU\Environment), equivalent to
            // ~/.bash_profile / ~/.zshrc entries. PATH is additive so that the
            // user's bin folders are appended rather than replacing the system PATH.
            foreach (System.Collections.DictionaryEntry kv in
                     Environment.GetEnvironmentVariables(EnvironmentVariableTarget.User))
            {
                if (kv.Key is not string key || kv.Value?.ToString() is not string val)
                    continue;

                string expanded = Environment.ExpandEnvironmentVariables(val);

                if (key.Equals("PATH", StringComparison.OrdinalIgnoreCase) &&
                    psi.Environment.TryGetValue("PATH", out string? existingPath) &&
                    !string.IsNullOrEmpty(existingPath))
                {
                    psi.Environment[key] = existingPath.TrimEnd(';') + ";" + expanded;
                }
                else
                {
                    psi.Environment[key] = expanded;
                }
            }
        }

        internal static string MakeWebSocketUrl()
        {
            string baseUrl = ApiClient.BaseUrl;
            string wsUrl = baseUrl
                .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase)
                .Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase);
            return wsUrl.TrimEnd('/') + "/ws/omni-agent";
        }

        // Tag parsing, JSON options and the AgentMessage wire type live in
        // AgentRunner.Wire.cs (platform-neutral, shared with windows.Tests).
    }
}
