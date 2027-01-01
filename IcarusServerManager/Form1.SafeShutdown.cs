using System.Diagnostics;
using IcarusServerManager.Models;
using IcarusServerManager.Services;

namespace IcarusServerManager;

public partial class Form1
{
    private SaveSession? _saveSession;
    private VerifiedSave? _saveResult;
    private string? _saveFailure;
    private int _autosaveMinutes;
    private CancellationTokenSource? _saveWait;
    private readonly Label _lastSaveLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _saveStatusLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _cancelSave = new() { Name = "cancelSaveWait", Text = "Cancel wait", AutoSize = true, Enabled = false };

    private Control BuildSaveBar()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        _cancelSave.Click += (_, _) => _saveWait?.Cancel();
        panel.Controls.AddRange([_lastSaveLabel, _saveStatusLabel, _cancelSave]);
        return panel;
    }

    private string? DisplayedWorldPath() => serverStarted
        ? _saveSession?.Current.Path
        : TryGetLastProspectJsonPath() ?? _saveSession?.Current.Path;

    private void RefreshSaveDisplay()
    {
        var world = _saveSession?.Current;
        var path = DisplayedWorldPath();
        var last = File.Exists(path) ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss") : "—";
        var changed = _lastSaveLabel.Text != $"Last Save: {last}" || _lastSaveLabel.Tag as string != path;
        _lastSaveLabel.Text = $"Last Save: {last}";
        _lastSaveLabel.Tag = path;
        SetStat("Last Save", last);
        if (_saveWait == null)
        {
            var state = _saveFailure ?? (_saveResult?.BackupPath != null && _saveResult.World.Path == path ? "Backup verified" :
                !serverStarted ? "Offline" : world?.LobbyUtc != null ? "Lobby" :
                world?.Path == null ? "Detecting world" : "Monitoring " + Path.GetFileNameWithoutExtension(world.Path));
            SetSaveStatus(state);
        }
        if (changed && settingsTabControl.SelectedTab == _lastWorldTab && _lastWorldTab != null)
            RefreshLastWorldTab();
    }

    private void SetSaveStatus(string state)
    {
        _saveStatusLabel.Text = $"Save Status: {state}";
        SetStat("Save Status", state);
    }

    private async Task<bool> VerifyBeforeShutdownAsync(Process proc)
    {
        var seconds = managerOptions.SaveVerificationTimeoutSeconds > 0
            ? managerOptions.SaveVerificationTimeoutSeconds : _autosaveMinutes * 60 + 30;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var cancel = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancel.Token);
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        var elapsed = Stopwatch.StartNew();
        _saveWait = cancel;
        _saveResult = null;
        _saveFailure = null;
        _cancelSave.Enabled = true;
        startServerButton.Enabled = forceKillServerButton.Enabled = false;
        try
        {
            var session = _saveSession ?? throw new InvalidOperationException("Missing world tracking for this launch.");
            void ShowProgress()
            {
                var remaining = Math.Max(0, seconds - (int)elapsed.Elapsed.TotalSeconds);
                SetSaveStatus($"Waiting for {session.WaitingFor} ({remaining}s)");
                UpdateStatus($"Safe shutdown — waiting for {session.WaitingFor} ({remaining}s)");
            }
            logger.Info($"Safe shutdown: waiting up to {seconds}s for a verified save of {session.Current.Path ?? "the active world"}. Pause gameplay or use /ReturnToLobby in game.");
            var directory = Path.Combine(AppContext.BaseDirectory, "backups", "SafeShutdown");
            var verification = session.VerifyAsync(directory, linked.Token);
            ShowProgress();
            timer.Tick += (_, _) => ShowProgress();
            timer.Start();
            var result = await verification.WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(serverProc, proc) || SafeProcessHasExited(proc) || !session.StillCurrent(result))
                throw new InvalidOperationException("The process or world changed during verification.");
            if (result.Stamp == null && playerTracker.OnlineCount > 0)
                throw new InvalidOperationException("Players detected without a confirmed world save.");
            _saveResult = result;
            logger.Info(result.Stamp == null ? "Safe shutdown: lobby with no loaded world." :
                $"Safe shutdown: save verified at {result.Stamp.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}. Backup verified: {result.BackupPath}");
            return true;
        }
        catch (Exception ex)
        {
            var reason = timeout.IsCancellationRequested ? $"Timed out waiting for {_saveSession?.WaitingFor}." :
                cancel.IsCancellationRequested ? "Wait cancelled." : ex.Message;
            _saveFailure = "Shutdown cancelled — retry Stop";
            logger.Warn($"Safe shutdown cancelled. {reason} No shutdown signal sent. Automatic restarts paused.");
            UpdateStatus("Shutdown cancelled — automatic restarts paused. Retry Stop.");
            if (!cancel.IsCancellationRequested)
                PostDiscordWebhook(DiscordWebhookEventKind.SaveFailure, "Safe shutdown cancelled",
                    reason + " No shutdown signal sent. Automatic restarts paused.");
            return false;
        }
        finally
        {
            timer.Stop();
            _saveWait = null;
            _cancelSave.Enabled = false;
            startServerButton.Enabled = true;
            forceKillServerButton.Enabled = serverStarted;
            if (_saveFailure != null)
                RefreshSaveDisplay();
            else
                SetSaveStatus(_saveResult?.BackupPath == null ? "Empty lobby" : "Backup verified");
        }
    }
}
