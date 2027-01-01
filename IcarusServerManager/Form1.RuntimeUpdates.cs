using IcarusServerManager.Models;
using IcarusServerManager.Services;
using IcarusServerManager.UI;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace IcarusServerManager;

public partial class Form1 : Form
{
    private void SetupTimers()
    {
        // Stop timer callbacks before WinForms disposes the controls they update.
        components ??= new System.ComponentModel.Container();
        components.Add(policyTimer);
        components.Add(metricsTimer);
        components.Add(updateTimer);
        components.Add(heartbeatTimer);
        policyTimer.Tick += (_, _) => EvaluatePolicies();
        metricsTimer.Tick += (_, _) => UpdateStats();
        updateTimer.Tick += (_, _) =>
        {
            CheckScheduledRestart();
            _ = TickManagerUpdateCheckAsync();
        };
        heartbeatTimer.Tick += (_, _) => HeartbeatDiscordTick();
        policyTimer.Start();
        metricsTimer.Start();
        updateTimer.Start();
        heartbeatTimer.Start();
    }

    private void PrimeInstallPathWebhookState()
    {
        if (string.IsNullOrWhiteSpace(serverLocationBox.Text))
        {
            _installPathPreviouslyValid = false;
            return;
        }

        _installPathPreviouslyValid = File.Exists(GetExpectedServerExecutablePath());
    }

    private void HeartbeatDiscordTick()
    {
        if (managerOptions.DiscordWebhookHeartbeatIntervalHours <= 0)
        {
            return;
        }

        var hours = managerOptions.DiscordWebhookHeartbeatIntervalHours;
        var now = DateTime.UtcNow;
        if (_lastDiscordHeartbeatUtc == DateTime.MinValue)
        {
            _lastDiscordHeartbeatUtc = now;
            return;
        }

        if ((now - _lastDiscordHeartbeatUtc).TotalHours < hours)
        {
            return;
        }

        _lastDiscordHeartbeatUtc = now;
            PostDiscordWebhook(
                DiscordWebhookEventKind.ManagerHeartbeat,
                "Still here",
                "_Quiet pulse from the manager — game state is in the fields below._",
                DiscordWebhookEmbedFactory.BuildHeartbeatExtras(managerOptions, currentServerSettings, serverStarted, startTime, lastRestartReason));
    }

    private bool _checkServerConsole;

    private async void EvaluatePolicies()
    {
        try
        {
            // Policy evaluation must not race a start/stop/restart or an install: a crash flag that
            // is still set while a replacement is being prepared would otherwise burn the retry
            // budget on every timer tick.
            if (_lifecycleDepth > 0 || _startInProgress || _installInProgress || _isClosing || _serverExitUnconfirmed || _saveFailure != null)
            {
                return;
            }

            if (_checkServerConsole && serverStarted && serverProc is { } server &&
                DateTime.Now - startTime >= TimeSpan.FromSeconds(10) && !SafeProcessHasExited(server))
            {
                _checkServerConsole = false;
                if (WindowsConsoleShutdown.CheckConsole(server.Id, logger))
                    logger.Info($"Private Windows console verified for PID {server.Id}. Ctrl+C is available.");
                else
                    logger.Warn("Server console unavailable at startup. Stop will retry Ctrl+C and try a normal window close if needed.");
            }

            var sample = metricsSampler.Sample(serverProc, startTime);
            var decision = restartPolicyService.Evaluate(
                managerOptions,
                serverStarted,
                startTime,
                DateTime.Now,
                crashed: crashDetected,
                memoryMb: sample.MemoryMb,
                maybeEmptyFromLogs: playerTracker.OnlineCount == 0);

            if (decision.ShouldWarn)
            {
                logger.Warn(decision.Reason);
                if (!_discordPolicyWarningActive)
                {
                    _discordPolicyWarningActive = true;
                    PostDiscordWebhook(
                        DiscordWebhookEventKind.RestartWarning,
                        "Heads-up",
                        DiscordWebhookEmbedFactory.TruncateDescription(decision.Reason, managerOptions),
                        DiscordWebhookEmbedFactory.BuildOperationalExtras(managerOptions, currentServerSettings));
                }
            }
            else
            {
                _discordPolicyWarningActive = false;
            }

            if (decision.ShouldRestart)
            {
                await RestartServerAsync(decision.Reason);
            }
        }
        catch (Exception ex)
        {
            logger.Error("Policy evaluation failed.", ex);
        }
    }

    private void UpdateStats()
    {
        RefreshSaveDisplay();
        var sample = metricsSampler.Sample(serverProc, startTime);
        metricsHistory.Add(sample);
        if (metricsHistory.Count > 1000)
        {
            metricsHistory.RemoveRange(0, 200);
        }

        var restartCountdown = startTime.AddMinutes(managerOptions.IntervalRestartMinutes) - DateTime.Now;
        var health = "Green";
        if (sample.MemoryMb > managerOptions.HighMemoryMbThreshold * 0.9)
        {
            health = "Yellow";
        }

        if (!serverStarted)
        {
            health = "Red";
        }

        SetStat("Uptime", sample.Uptime.ToString(@"dd\.hh\:mm\:ss"));
        SetStat("RestartCountdown", restartCountdown.TotalSeconds > 0 ? restartCountdown.ToString(@"hh\:mm\:ss") : "due");
        SetStat("LastRestartReason", lastRestartReason);
        SetStat("CrashCount", crashCount.ToString());
        SetStat("CpuPercent", $"{sample.CpuPercent:F1}%");
        SetStat("MemoryMb", $"{sample.MemoryMb:F0} MB");
        SetStat("Health", health);
        SetStat("RestartHistory", restartHistory.Count == 0 ? "-" : restartHistory[^1]);
        UpdateOnlinePlayersPanel();
        UpdateMetricsChart();
    }

    private void RefreshLivePlayers()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(RefreshLivePlayers);
            }
            catch (InvalidOperationException)
            {
                // Handle destroyed while a final output line was being processed.
            }
            return;
        }

        var online = playerTracker.Online;
        // Avoid rebuilding up to 500 rows while the player tab is hidden.
        if (_playersView is { Visible: true })
        {
            _playersView.Render(online, playerTracker.History, currentServerSettings.MaxPlayers, serverStarted);
        }
        RenderStatsPlayers(online);
    }

    private void RenderStatsPlayers(IReadOnlyList<PlayerSession> online)
    {
        if (_onlinePlayersList == null) return;

        _onlinePlayersList.BeginUpdate();
        try
        {
            var items = _onlinePlayersList.Items;
            items.Clear();
            foreach (var player in online)
            {
                items.Add($"Live: {player.Name}  {player.UserId}".TrimEnd());
            }

            if (online.Count == 0)
            {
                items.Add(serverStarted ? "No live joins detected." : "Server offline.");
            }

            if (_prospectPlayersCache != null)
            {
                foreach (var member in _prospectPlayersCache.Members.Where(m => m.IsCurrentlyPlaying))
                {
                    items.Add($"Save snapshot: {member.CharacterName} ({member.AccountName})  {member.UserId}");
                }
            }
        }
        finally
        {
            _onlinePlayersList.EndUpdate();
        }
    }

    private void UpdateOnlinePlayersPanel()
    {
        // The optional save snapshot never decides whether a player is currently connected.
        try
        {
            var path = TryGetLastProspectJsonPath();
            if (path == null || !File.Exists(path))
            {
                _prospectPlayersCache = null;
            }
            else
            {
                var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}";
                if (_prospectPlayersCache == null || _prospectPlayersCacheKey != key ||
                    (DateTime.UtcNow - _prospectPlayersCacheUtc).TotalSeconds > 8)
                {
                    _prospectPlayersCache = ProspectSummaryReader.Read(path);
                    _prospectPlayersCacheKey = key;
                    _prospectPlayersCacheUtc = DateTime.UtcNow;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _prospectPlayersCache = null;
        }

        RenderStatsPlayers(playerTracker.Online);
    }


    private void UpdateMetricsChart()
    {
        if (metricsGraph == null)
        {
            return;
        }

        metricsGraph.Invalidate();
    }

    /// <summary>
    /// Scheduled action contract: the configured time starts a scheduled <em>restart</em> (it never
    /// runs SteamCMD). The occurrence key is the action itself — local date plus the configured
    /// time — so repeated timer ticks inside the same minute cannot start a second restart. The
    /// notification is posted only as part of that same occurrence.
    /// </summary>
    private void CheckScheduledRestart()
    {
        if (_isClosing || _serverExitUnconfirmed || _saveFailure != null)
        {
            return;
        }

        // Cheap self-healing for a retained installer that has since exited (for example when the
        // Exited notification could not be marshalled to the UI thread).
        RefreshInstallerState();

        if (!managerOptions.UpdateScheduleEnabled)
        {
            return;
        }

        if (!ScheduledRestartPolicy.TryParseSchedule(managerOptions.UpdateScheduleTime, out _))
        {
            logger.Warn($"Scheduled restart ignored: '{managerOptions.UpdateScheduleTime}' is not a valid HH:mm time.");
            return;
        }

        var now = DateTime.Now;
        if (!_scheduledRestartPolicy.IsDue(managerOptions, now, out var occurrence))
        {
            return;
        }

        // Do not consume the occurrence while another operation owns the lifecycle: a later tick
        // inside the grace window can still perform it.
        if (LifecycleOperationInProgress || restartInProgress || _installerExitUnconfirmed)
        {
            logger.Warn("Scheduled restart deferred: another lifecycle operation is in progress.");
            UpdateStatus("Scheduled restart deferred — operation in progress");
            return;
        }

        _scheduledRestartPolicy.MarkConsumed(occurrence);
        PostDiscordWebhook(
            DiscordWebhookEventKind.ScheduledUpdateWindow,
            "Scheduled restart window",
            serverStarted
                ? "*Scheduled time hit* — a restart will run if your policies allow it."
                : "*Scheduled time hit* — the server was already idle, so no restart was needed.",
            DiscordWebhookEmbedFactory.BuildOperationalExtras(managerOptions, currentServerSettings));

        logger.Info("Scheduled restart window reached.");
        if (serverStarted)
        {
            _ = RestartServerAsync("Scheduled restart window");
        }
        else
        {
            logger.Info("Scheduled restart window: server already idle; no action started.");
        }
    }

    private async Task TickManagerUpdateCheckAsync()
    {
        if (!managerOptions.ManagerUpdateCheckEnabled)
        {
            return;
        }

        if (_lastManagerUpdateCheckUtc != DateTime.MinValue &&
            (DateTime.UtcNow - _lastManagerUpdateCheckUtc).TotalHours < managerOptions.ManagerUpdateCheckIntervalHours)
        {
            return;
        }

        await CheckForManagerUpdateAsync(userInitiated: false).ConfigureAwait(true);
    }

    private bool ManagerUpdateBlocked =>
        _isClosing || IsDisposed || Disposing || LifecycleOperationInProgress || restartInProgress ||
        _installerExitUnconfirmed || serverStarted || _serverExitUnconfirmed ||
        (serverProc is { } proc && !SafeProcessHasExited(proc));

    private async Task CheckForManagerUpdateAsync(bool userInitiated)
    {
        if (_managerUpdateRequest != null || (!userInitiated && !managerOptions.ManagerUpdateCheckEnabled))
        {
            return;
        }

        if (ManagerUpdateBlocked)
        {
            if (userInitiated && !_isClosing && !IsDisposed)
            {
                MessageBox.Show(this, "Stop the game server and wait for any server operation to finish before checking for updates.",
                    "Manager updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        using var request = new CancellationTokenSource();
        _managerUpdateRequest = request;
        _lastManagerUpdateCheckUtc = DateTime.UtcNow;
        try
        {
            var rel = await managerUpdateService.GetLatestReleaseAsync(managerOptions.ManagerUpdateIncludePrerelease, request.Token)
                .ConfigureAwait(true);
            if (request.IsCancellationRequested || ManagerUpdateBlocked ||
                (!userInitiated && !managerOptions.ManagerUpdateCheckEnabled)) return;

            if (rel == null)
            {
                if (userInitiated)
                {
                    MessageBox.Show(this, $"No compatible Windows x64 manager release is available on {ManagerUpdateService.Repository}.",
                        "Manager updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                return;
            }

            var current = GetCurrentManagerVersion();
            if (rel.Version <= current)
            {
                if (userInitiated)
                {
                    MessageBox.Show(
                        this,
                        $"You're already on the latest manager build.\n\nCurrent version: v{current}\nLatest: {rel.TagName}",
                        "Manager updates",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }

            if (_managerUpdatePromptShownThisRun && !userInitiated)
            {
                return;
            }

            _managerUpdatePromptShownThisRun = true;
            var ask = managerOptions.ManagerUpdatePromptBeforeDownload || userInitiated;
            if (ask)
            {
                var prompt = MessageBox.Show(
                    this,
                    $"A newer manager release is available on {ManagerUpdateService.Repository}.\n\nCurrent version: v{current}\nLatest: {rel.TagName}\n\nDownload, install, and restart now?",
                    "Manager update available",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information,
                    MessageBoxDefaultButton.Button1);
                if (prompt != DialogResult.Yes)
                {
                    return;
                }
            }

            await DownloadAndInstallManagerUpdateAsync(rel, userInitiated, request.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Server startup, installation or closing takes priority over an update.
        }
        catch (Exception ex)
        {
            logger.Warn($"Manager update check failed: {ex.Message}");
            if (userInitiated)
            {
                MessageBox.Show(this, $"Update check failed:\n{ex.Message}", "Manager updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _managerUpdateRequest = null;
        }
    }

    private static Version GetCurrentManagerVersion()
    {
        var v = typeof(Form1).Assembly.GetName().Version;
        if (v == null)
        {
            return new Version(0, 0, 0);
        }

        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Keeps footer text aligned with <see cref="GetCurrentManagerVersion"/> (same source as update checks).</summary>
    private void ApplyManagerVersionFooter()
    {
        var v = GetCurrentManagerVersion();
        copyrightLabel.Text = $"v{v.Major}.{v.Minor}.{v.Build} | Icarus Server Manager";
    }

    private async Task DownloadAndInstallManagerUpdateAsync(ManagerReleaseInfo release, bool userInitiated, CancellationToken ct)
    {
        // Prompts and HTTP calls yield to the UI. Recheck before downloading and installing.
        bool Blocked() => ct.IsCancellationRequested || ManagerUpdateBlocked ||
            (!userInitiated && !managerOptions.ManagerUpdateCheckEnabled);
        if (Blocked()) return;

        var updaterExe = Path.Combine(AppContext.BaseDirectory, "ManagerUpdater.exe");
        if (!File.Exists(updaterExe))
        {
            MessageBox.Show(
                this,
                "ManagerUpdater.exe was not found next to the manager executable. Re-download the full package and try again.",
                "Manager updates",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        UpdateStatus("Downloading manager update...");
        logger.Info($"Downloading manager update asset: {release.AssetName}");

        var tempRoot = Path.Combine(Path.GetTempPath(), "IcarusServerManager-Update", Guid.NewGuid().ToString("N"));
        var zipPath = Path.Combine(tempRoot, release.AssetName);
        var extractDir = Path.Combine(tempRoot, "extract");
        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(extractDir);

        await managerUpdateService.DownloadAssetAsync(release, zipPath, ct).ConfigureAwait(true);
        if (Blocked()) return;
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        var extractedExe = Directory.GetFiles(extractDir, ManagerMainExeName, SearchOption.AllDirectories).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(extractedExe))
        {
            throw new InvalidOperationException("Downloaded release zip does not contain IcarusServerManager.exe.");
        }

        var extractedRoot = Path.GetDirectoryName(extractedExe)!;
        var assembly = System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(extractedRoot, "IcarusServerManager.dll"));
        if (assembly.Name != "IcarusServerManager" || assembly.Version?.ToString(3) != release.Version.ToString())
        {
            throw new InvalidDataException("The downloaded manager version does not match the release tag.");
        }
        var currentDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var currentProcId = Environment.ProcessId;

        var args = new[]
        {
            "--source", extractedRoot,
            "--target", currentDir,
            "--pid", currentProcId.ToString(),
            "--exe", ManagerMainExeName
        };

        if (Blocked()) return;

        Process.Start(new ProcessStartInfo
        {
            FileName = updaterExe,
            WorkingDirectory = currentDir,
            UseShellExecute = false,
            Arguments = string.Join(" ", args.Select(QuoteArg))
        });

        logger.Info($"Launching ManagerUpdater.exe for {release.TagName} and closing manager.");
        Close();
    }

    private static string QuoteArg(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return "\"\"";
        }

        return s.Contains(' ') ? $"\"{s}\"" : s;
    }

    private void SetStat(string key, string value)
    {
        if (!statsLabels.TryGetValue(key, out var label))
        {
            return;
        }

        label.Text = $"{key}: {value}";
    }

    private void ApplyTheme()
    {
        themeManager.ApplyTheme(this, managerOptions.Theme);
        // The themed buttons are taller than the designer defaults. Keep the countdown visible.
        primaryPanel.Height = primaryPanel.Height - primaryPanel.ClientSize.Height +
            primaryPanel.Controls.Cast<Control>().Sum(control => control.Height);
        _playersView?.ApplyPalette(managerOptions.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase));
        ApplyChartTheme();
        if (serverStarted)
        {
            startServerButton.BackColor = Color.Green;
            startServerButton.ForeColor = Color.White;
        }
        else
        {
            startServerButton.BackColor = Color.Maroon;
            startServerButton.ForeColor = Color.White;
        }

        var dark = managerOptions.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        if (forceKillServerButton.Enabled)
        {
            forceKillServerButton.BackColor = dark ? Color.FromArgb(180, 90, 0) : Color.DarkOrange;
            forceKillServerButton.ForeColor = Color.White;
        }
        else
        {
            forceKillServerButton.BackColor = dark ? Color.FromArgb(53, 56, 66) : SystemColors.ControlDark;
            forceKillServerButton.ForeColor = dark ? Color.FromArgb(200, 200, 205) : Color.Black;
        }
    }

    private void ApplyChartTheme()
    {
        if (metricsGraph == null)
        {
            return;
        }

        var dark = managerOptions.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        metricsGraph.BackColor = dark ? Color.FromArgb(45, 45, 48) : Color.White;
        metricsGraph.Invalidate();
    }

    private void RenderMetricsGraph(PaintEventArgs e)
    {
        if (metricsGraph == null)
        {
            return;
        }

        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var dark = managerOptions.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        var gridColor = dark ? Color.FromArgb(80, 80, 80) : Color.Gainsboro;
        var textColor = dark ? Color.Gainsboro : Color.Black;
        var cpuColor = dark ? Color.DeepSkyBlue : Color.Blue;
        var memColor = dark ? Color.Orange : Color.DarkOrange;

        var rect = new Rectangle(50, 20, Math.Max(1, metricsGraph.Width - 80), Math.Max(1, metricsGraph.Height - 60));
        using var gridPen = new Pen(gridColor, 1);
        using var axisPen = new Pen(textColor, 1);
        using var font = new Font("Segoe UI", 8f);
        using var cpuPen = new Pen(cpuColor, 2);
        using var memPen = new Pen(memColor, 2);
        using var textBrush = new SolidBrush(textColor);

        for (var i = 0; i <= 5; i++)
        {
            var y = rect.Top + (i * rect.Height / 5f);
            g.DrawLine(gridPen, rect.Left, y, rect.Right, y);
        }

        g.DrawRectangle(axisPen, rect);
        g.DrawString("CPU % / Memory MB (last 120 samples)", font, textBrush, rect.Left, 2);
        g.DrawString("CPU", font, new SolidBrush(cpuColor), rect.Right - 90, 2);
        g.DrawString("MEM", font, new SolidBrush(memColor), rect.Right - 50, 2);

        var window = metricsHistory.TakeLast(120).ToList();
        if (window.Count < 2)
        {
            return;
        }

        var maxMem = Math.Max(100, window.Max(x => x.MemoryMb));
        var cpuPoints = new PointF[window.Count];
        var memPoints = new PointF[window.Count];
        for (var i = 0; i < window.Count; i++)
        {
            var x = rect.Left + (i / (float)(window.Count - 1)) * rect.Width;
            var cpuY = rect.Bottom - (float)(Math.Clamp(window[i].CpuPercent, 0, 100) / 100d) * rect.Height;
            var memY = rect.Bottom - (float)(window[i].MemoryMb / maxMem) * rect.Height;
            cpuPoints[i] = new PointF(x, cpuY);
            memPoints[i] = new PointF(x, memY);
        }

        g.DrawLines(cpuPen, cpuPoints);
        g.DrawLines(memPen, memPoints);
    }

    private void RunSetupWizardIfNeeded()
    {
        if (!string.IsNullOrWhiteSpace(serverLocationBox.Text.Trim()))
        {
            return;
        }

        var r = MessageBox.Show(
            this,
            "No dedicated server install folder is set yet.\n\nOpen the setup wizard to choose the folder (the directory that will contain Icarus\\Binaries\\Win64\\IcarusServer-Win64-Shipping.exe)?",
            "Welcome",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1);
        if (r == DialogResult.Yes)
        {
            OpenSetupWizard();
        }
    }

    private void OpenSetupWizard()
    {
        using var wizard = new SetupWizardForm(serverLocationBox.Text);
        if (wizard.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(wizard.SelectedPath))
        {
            ApplyServerInstallPath(wizard.SelectedPath);
        }
    }

    private void ApplyServerInstallPath(string folder)
    {
        if (_installInProgress || _installerExitUnconfirmed)
        {
            UpdateStatus("Wait for SteamCMD to exit before changing the install folder");
            return;
        }
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        folder = folder.Trim();
        Properties.Settings.Default.serverLocation = folder;
        Properties.Settings.Default.Save();
        serverLocationBox.Text = folder;
        PrimeInstallPathWebhookState();
        UpdateServerAvailability();
        LoadIniToUi();
    }

    private void ExportMetricsCsv()
    {
        using var dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", FileName = "icarus-metrics.csv" };
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Timestamp,CpuPercent,MemoryMb,UptimeSeconds");
        foreach (var row in metricsHistory)
        {
            sb.AppendLine($"{row.Timestamp:O},{row.CpuPercent:F2},{row.MemoryMb:F2},{row.Uptime.TotalSeconds:F0}");
        }

        File.WriteAllText(dialog.FileName, sb.ToString());
        logger.Info($"Exported metrics CSV: {dialog.FileName}");
    }

        private void selectLocationButton_Click(object sender, EventArgs e)
    {
        folderBrowser.Description = "Select the dedicated server install folder (game root).";
        if (folderBrowser.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ApplyServerInstallPath(folderBrowser.SelectedPath);
    }

    private void UpdateServerAvailability()
    {
        var exe = GetExpectedServerExecutablePath();
        var valid = File.Exists(exe);
        if (!valid && _installPathPreviouslyValid)
        {
            PostDiscordWebhook(
                DiscordWebhookEventKind.InstallPathIssue,
                "Game binary missing",
                DiscordWebhookEmbedFactory.TruncateDescription(exe, managerOptions),
                DiscordWebhookEmbedFactory.BuildOperationalExtras(managerOptions, currentServerSettings));
        }

        _installPathPreviouslyValid = valid;
        if (!valid)
        {
            logger.Warn("Icarus installation not found at selected location.");
            if (!serverStarted)
            {
                startServerButton.Enabled = false;
                UpdateStatus("Waiting for install");
            }
        }
        else
        {
            logger.Info("Icarus installation found.");
            startServerButton.Enabled = true;
            if (!serverStarted)
            {
                UpdateStatus("Idle");
            }
        }
    }

    /// <summary>
    /// The install location the manager treats as configured. The persisted setting is authoritative;
    /// the read-only location box is only a fallback so a fresh session can still resolve the path.
    /// </summary>
    private string GetConfiguredInstallLocation()
    {
        var configured = Properties.Settings.Default.serverLocation;
        return string.IsNullOrWhiteSpace(configured) ? serverLocationBox.Text.Trim() : configured.Trim();
    }

    /// <summary>
    /// Single source for the expected game server executable path. The installer's success check and
    /// <see cref="StartProcess"/> must agree, so "SteamCMD succeeded" cannot disagree with what the
    /// manager is willing to launch.
    /// </summary>
    private string GetExpectedServerExecutablePath(string? installLocation = null)
    {
        var root = string.IsNullOrWhiteSpace(installLocation) ? GetConfiguredInstallLocation() : installLocation.Trim();
        return Path.Combine(root, "Icarus", "Binaries", "Win64", "IcarusServer-Win64-Shipping.exe");
    }

    /// <summary>
    /// Releases a retained installer handle only once its exit is confirmed, so the manager never
    /// disposes the only handle to a still-running SteamCMD process.
    /// </summary>
    private bool TryReleaseExitedInstaller(out string reason)
    {
        reason = string.Empty;
        var installer = _installerProc;
        if (installer is null)
        {
            _installerExitUnconfirmed = false;
            return true;
        }

        if (!SafeProcessHasExited(installer))
        {
            _installerExitUnconfirmed = true;
            reason = "The previous SteamCMD install/update is still running. Wait for it to exit before starting another one.";
            return false;
        }

        ReleaseInstallerProcess(installer);
        return true;
    }

    private void ReleaseInstallerProcess(Process installer)
    {
        if (!ReferenceEquals(_installerProc, installer))
        {
            // A newer installer owns the field; never dispose another operation's handle.
            return;
        }

        _installerProc = null;
        _installerExitUnconfirmed = false;
        try
        {
            installer.Dispose();
        }
        catch (Exception ex)
        {
            logger.Warn($"Installer dispose failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Clears a retained installer handle that has since exited, so a stale "still running" flag
    /// can never permanently block start, install, or close.
    /// </summary>
    private void RefreshInstallerState()
    {
        // An active attempt owns its handle until it has collected the exit code and output.
        if (_installInProgress) return;
        var installer = _installerProc;
        if (installer is null || !SafeProcessHasExited(installer))
        {
            return;
        }

        ReleaseInstallerProcess(installer);
        installServerButton.Enabled = true;
    }

    /// <summary>
    /// Called (marshalled to the UI thread) when a retained installer finally exits after a timeout.
    /// Only the retry affordance is restored: readiness is never claimed from this path.
    /// </summary>
    private void OnInstallerExited(Process installer)
    {
        void apply()
        {
            if (!ReferenceEquals(_installerProc, installer) || _installInProgress)
            {
                return;
            }

            logger.Info("Retained SteamCMD installer exited; install/update can be retried.");
            ReleaseInstallerProcess(installer);
            installServerButton.Enabled = true;
            UpdateStatus("Installer finished — check the log and retry if needed");
        }

        try
        {
            if (IsDisposed || Disposing)
            {
                return;
            }

            if (IsHandleCreated && InvokeRequired)
            {
                BeginInvoke(apply);
            }
            else
            {
                apply();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async Task HandleTimedOutInstallerAsync(Process installer)
    {
        logger.Error("Install/update timed out after 30 minutes; attempting to terminate the installer.");
        UpdateStatus("Install timed out — stopping installer");

        try
        {
            if (!SafeProcessHasExited(installer))
            {
                installer.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            logger.Warn($"Could not terminate the timed-out installer: {ex.Message}");
        }

        var exited = await Task.Run(() =>
        {
            try
            {
                return installer.WaitForExit(10000) || SafeProcessHasExited(installer);
            }
            catch
            {
                return SafeProcessHasExited(installer);
            }
        }).ConfigureAwait(true);

        if (exited || SafeProcessHasExited(installer))
        {
            ReleaseInstallerProcess(installer);
            FailInstall("SteamCMD did not finish within 30 minutes and was terminated. The server was not marked ready.");
            return;
        }

        // Still running: retain the only handle, block a duplicate install and claim nothing.
        _installerExitUnconfirmed = true;
        logger.Error("SteamCMD is still running after the timeout; its handle is retained and a duplicate install is blocked.");
        UpdateStatus("Install timed out — installer still running");
        MessageBox.Show(
            this,
            "Install/update timed out, and the SteamCMD process is still running.\n\nThe manager keeps a handle to it and will not start another install until it exits. Check the SteamCMD log; the server is not marked ready to start.",
            "Install/update",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private async Task<int> RunInstallerAsync(ProcessStartInfo info, SteamCmdUpdate output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var installer = new Process { StartInfo = info, EnableRaisingEvents = true };
        void LogLine(string? line, bool stderr)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            output.Observe(line);
            if (stderr) logger.Warn($"SteamCMD: {line}");
            else logger.Info($"SteamCMD: {line}");
        }
        installer.OutputDataReceived += (_, e) => LogLine(e.Data, false);
        installer.ErrorDataReceived += (_, e) => LogLine(e.Data, true);
        installer.Exited += (_, _) => OnInstallerExited(installer);
        try
        {
            installer.Start();
        }
        catch
        {
            TryDisposeUnstartedProcess(installer);
            throw;
        }

        _installerProc = installer;
        _installerExitUnconfirmed = true;
        installer.BeginOutputReadLine();
        installer.BeginErrorReadLine();
        await installer.WaitForExitAsync(token);
        var code = installer.ExitCode;
        ReleaseInstallerProcess(installer);
        return code;
    }

    private async void installServerButton_Click(object sender, EventArgs e)
    {
        if (_isClosing)
        {
            return;
        }

        RefreshInstallerState();

        if (_installInProgress)
        {
            logger.Warn("Install ignored: an install/update is already running.");
            UpdateStatus("Install already in progress");
            return;
        }

        if (serverStarted || (serverProc != null && !SafeProcessHasExited(serverProc)))
        {
            logger.Warn("Install blocked. Stop the server and wait for exit before updating.");
            UpdateStatus("Stop the server before updating");
            return;
        }

        if (LifecycleOperationInProgress || restartInProgress)
        {
            logger.Warn("Install ignored: a server lifecycle operation is in progress.");
            UpdateStatus("Install blocked — server operation in progress");
            MessageBox.Show(
                this,
                "A start, stop, or restart is still in progress. Try the install/update again when the server operation has finished.",
                "Install/update",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (!TryReleaseExitedInstaller(out var installerBlockReason))
        {
            logger.Warn(installerBlockReason);
            UpdateStatus("Install blocked — previous installer still running");
            MessageBox.Show(this, installerBlockReason, "Install/update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var installDir = GetConfiguredInstallLocation();
        if (string.IsNullOrWhiteSpace(installDir))
        {
            FailInstall("Set the server install folder before installing.");
            return;
        }

        var expectedExe = GetExpectedServerExecutablePath(installDir);
        _managerUpdateRequest?.Cancel();
        _installInProgress = true;
        installServerButton.Enabled = false;
        try
        {
            var info = SteamCmdUpdate.StartInfo(AppContext.BaseDirectory, installDir);
            if (!File.Exists(info.FileName))
                throw new FileNotFoundException($"SteamCMD not found at {info.FileName}.");

            UpdateStatus("Verifying pre-update world backup…");
            var backups = Path.Combine(AppContext.BaseDirectory, "backups", "PreUpdate");
            var directories = new[]
            {
                iniService.ResolveProspectsDirectory(installDir, managerOptions.UserDirOverride, managerOptions.SavedDirSuffix),
                iniService.ResolveProspectsDirectory(installDir, null, null)
            };
            foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var backup = await Task.Run(() => SteamCmdUpdate.Backup(directory, backups));
                    logger.Info(backup == null ? $"No world saves found in {directory}." :
                        $"Pre-update backup verified for {directory}: {backup}");
                }
                catch (Exception ex)
                {
                    FailInstall($"World backup failed for {directory}. SteamCMD was not started.\n{ex.Message}");
                    return;
                }
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            for (var attempt = 1; ; attempt++)
            {
                var progress = $"SteamCMD attempt {attempt}/{SteamCmdUpdate.MaxAttempts}";
                UpdateStatus(progress);
                logger.Info($"{progress} — updating app 2089300 in {installDir}");
                var output = new SteamCmdUpdate();
                int code;
                try
                {
                    code = await RunInstallerAsync(info, output, timeout.Token);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    if (_installerProc != null)
                        await HandleTimedOutInstallerAsync(_installerProc);
                    else
                        FailInstall("SteamCMD timed out before another attempt could start.");
                    return;
                }

                var error = output.Failure(code, expectedExe);
                if (error == null) break;

                var delay = TimeSpan.FromSeconds(attempt * 5);
                if (!output.CanRetry(attempt))
                {
                    var log = Path.Combine(info.WorkingDirectory, "logs", "content_log.txt");
                    FailInstall($"{progress} failed. {error}\n\nCheck the install folder, free disk space and write permissions.\nSteamCMD log: {log}");
                    return;
                }

                logger.Warn($"{progress} failed. {error} Retrying in {delay.TotalSeconds}s.");
                UpdateStatus($"SteamCMD retry in {delay.TotalSeconds}s");
                try
                {
                    await Task.Delay(delay, timeout.Token);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    FailInstall($"SteamCMD timed out while waiting to retry. {error}");
                    return;
                }
            }

            PostDiscordWebhook(
                DiscordWebhookEventKind.SteamCmdFinished,
                "SteamCMD finished",
                "*Install or update step completed.*",
                DiscordWebhookEmbedFactory.BuildOperationalExtras(managerOptions, currentServerSettings));
            Properties.Settings.Default.IsInit = false;
            Properties.Settings.Default.Save();
            UpdateServerAvailability();
            logger.Info("Install/update completed.");
        }
        catch (Exception ex)
        {
            FailInstall(ex.Message);
        }
        finally
        {
            _installInProgress = false;
            RefreshInstallerState();

            // A retained installer keeps the control disabled, so the user cannot launch a second
            // SteamCMD while the first may still be running.
            installServerButton.Enabled = _installerProc is null || SafeProcessHasExited(_installerProc);
        }
    }

    /// <summary>
    /// A failed new install must not enable Start. A previous installation may still exist.
    /// </summary>
    private void FailInstall(string reason)
    {
        logger.Error($"Install/update failed: {reason}");
        PostDiscordWebhook(
            DiscordWebhookEventKind.SteamCmdFinished,
            "SteamCMD install/update failed",
            DiscordWebhookEmbedFactory.TruncateDescription(reason, managerOptions),
            DiscordWebhookEmbedFactory.BuildDiagnosticExtras(managerOptions, currentServerSettings));
        if (!serverStarted && !File.Exists(GetExpectedServerExecutablePath()))
        {
            // A failure may have removed or not produced the executable; never leave Start enabled.
            // While the server runs the same control is "Stop Server" and must stay usable.
            startServerButton.Enabled = false;
        }

        UpdateStatus("Install failed — see log");
        MessageBox.Show(this, $"Install/update failed.\n\n{reason}", "Install/update", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

}
