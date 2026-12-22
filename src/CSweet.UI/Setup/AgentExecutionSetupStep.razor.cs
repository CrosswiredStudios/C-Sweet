using CSweet.Contracts.Setup;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace CSweet.UI.Setup;

public partial class AgentExecutionSetupStep
{
    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback<bool> VisibleChanged { get; set; }
    [Parameter] public Guid? TargetEnrollmentId { get; set; }
    [Parameter] public EventCallback<Guid?> EnrollmentChanged { get; set; }
    [Parameter] public EventCallback FleetChanged { get; set; }
    [Parameter] public EventCallback<Guid> Completed { get; set; }

    private enum SetupStage { Device, Install, Connect, Approve, Verify, Ready, Ended }
    private enum Confirmation { None, Revoke, Reject, Close }
    private static readonly DialogOptions Options = new()
    {
        FullWidth = true, MaxWidth = MaxWidth.Small, BackdropClick = false, CloseOnEscapeKey = false
    };
    private static readonly (string Label, string Icon)[] Steps =
    [
        ("Device", Icons.Material.Outlined.Computer), ("Install", Icons.Material.Outlined.Download),
        ("Connect", Icons.Material.Outlined.Link), ("Approve", Icons.Material.Outlined.VerifiedUser),
        ("Ready", Icons.Material.Outlined.CheckCircle)
    ];
    private static readonly (string Key, string Label, string Icon)[] Platforms =
    [
        ("windows", "Windows", Icons.Material.Filled.Window),
        ("macos", "macOS", Icons.Material.Outlined.LaptopMac),
        ("linux", "Linux", Icons.Material.Outlined.Terminal)
    ];

    private readonly CancellationTokenSource _lifetime = new();
    private Task? _watch;
    private IJSObjectReference? _jsModule;
    private ExecutionCapacityOnboardingResponse? _status;
    private ExecutionEnrollmentResponse? _issued;
    private Guid? _trackedId, _lastParameter;
    private SetupStage _selection;
    private Confirmation _confirmation;
    private bool _local, _busy, _readFailed, _expired, _wasVisible;
    private int _revision;
    private DateTimeOffset? _verifyingSince;
    private string _platform = "windows";
    private string? _error, _feedback;

    private (string Key, string Label, string Icon) SelectedPlatform => Platforms.Single(p => p.Key == _platform);
    private static string PlatformLabel(string key) => Platforms.FirstOrDefault(p => p.Key == key).Label ?? key;
    private string? Gateway => _status?.Packages?.ControlPlaneUrl is { Length: > 0 } gateway &&
        !string.IsNullOrWhiteSpace(gateway) ? gateway : null;

    // The server snapshot includes the entire fleet and only the newest active request.
    // A different Office's approval or heartbeat can never advance this setup.
    private ExecutionNodeSummaryResponse? Target => _trackedId is Guid id
        ? _status?.Nodes.FirstOrDefault(n => n.EnrollmentId == id) : null;
    private ExecutionEnrollmentResponse? Active => _status?.ActiveEnrollment is { } active && active.Id == _trackedId ? active : null;
    private ExecutionEnrollmentResponse? ActiveCode => (_issued ?? Active) is { Status: "available" } code &&
        code.ExpiresAt > DateTimeOffset.UtcNow ? code : null;
    private bool WaitingForComputer => _trackedId.HasValue && Stage == SetupStage.Connect;
    private SetupStage Stage => _trackedId is null ? _selection : Target switch
    {
        { Status: "revoked" } => SetupStage.Ended,
        { Status: "pendingapproval" } => SetupStage.Approve,
        { IsReadyForPlacement: true } => SetupStage.Ready,
        not null => SetupStage.Verify,
        _ when ActiveCode is not null || Active?.Status == "claimed" => SetupStage.Connect,
        _ => SetupStage.Ended
    };
    private int StepNumber => Math.Min((int)Stage + 1, Steps.Length);
    private bool SlowCheck => _verifyingSince < DateTimeOffset.UtcNow.AddSeconds(-30);
    private string BackgroundStatus => _readFailed ? "Couldn’t refresh Office setup." : _status is null ? "Checking setup…" : Stage switch
    {
        SetupStage.Ready => $"{Target!.MachineName} is ready.",
        SetupStage.Approve => $"{Target!.MachineName} needs approval.",
        SetupStage.Verify => $"Verifying {Target!.MachineName}…",
        SetupStage.Ended => "Connection request ended.",
        _ => "Waiting for the new Office to connect."
    };
    private static string Remaining(DateTimeOffset expiry) =>
        TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((expiry - DateTimeOffset.UtcNow).TotalSeconds))).ToString(@"mm\:ss");

    protected override async Task OnParametersSetAsync()
    {
        var opening = Visible && !_wasVisible;
        _wasVisible = Visible;
        var changed = _lastParameter != TargetEnrollmentId;
        _lastParameter = TargetEnrollmentId;
        if (changed && TargetEnrollmentId != _trackedId)
        {
            Reset();
            _trackedId = TargetEnrollmentId;
        }
        if (!opening && !changed) return;
        if (opening && !_trackedId.HasValue) Reset();
        await RefreshAsync();
    }

    private void Reset()
    {
        _revision++;
        _trackedId = null;
        _issued = null;
        _expired = false;
        _status = null;
        _selection = SetupStage.Device;
        _confirmation = Confirmation.None;
        _feedback = _error = null;
        _readFailed = false;
        _verifyingSince = null;
    }

    private void ContinueToInstall()
    {
        if (_local && _status?.LocalOperatingSystem is "windows" or "linux" or "macos")
            _platform = _status.LocalOperatingSystem;
        Select(SetupStage.Install);
    }

    private void ContinueToConnect() => Select(SetupStage.Connect);
    private void Back() => Select(_selection == SetupStage.Connect ? SetupStage.Install : SetupStage.Device);
    private void Select(SetupStage stage)
    {
        _feedback = _error = null;
        _selection = stage;
    }

    private async Task ResumeAsync(Guid id)
    {
        if (_busy || _trackedId.HasValue || _status?.ActiveEnrollment?.Id != id) return;
        _trackedId = id;
        await EnrollmentChanged.InvokeAsync(id);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        var revision = ++_revision;
        try
        {
            var status = await SetupApi.GetExecutionCapacityStatusAsync(_lifetime.Token);
            if (revision != _revision || _lifetime.IsCancellationRequested) return;
            if (_readFailed) _error = null;
            _readFailed = false;
            await ApplyAsync(status);
        }
        catch (Exception ex) when (IsRequestError(ex))
        {
            if (revision != _revision || _lifetime.IsCancellationRequested) return;
            _readFailed = true;
            _error = "Couldn’t check Office setup. Retry to get the latest status.";
        }
    }

    private async Task ApplyAsync(ExecutionCapacityOnboardingResponse status)
    {
        var previous = Stage;
        _status = status;
        if (_trackedId.HasValue) _watch ??= WatchAsync();
        if (_issued is not null && (Target is not null || Active?.Status == "claimed" ||
            _issued.ExpiresAt <= DateTimeOffset.UtcNow || status.ActiveEnrollment is null))
            _issued = null;
        if (Stage == SetupStage.Verify) _verifyingSince ??= DateTimeOffset.UtcNow;
        else _verifyingSince = null;
        if (Stage != previous)
        {
            _confirmation = Confirmation.None;
            _feedback = null;
            if (Target is not null) await FleetChanged.InvokeAsync();
        }
    }

    private async Task WatchAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                if (_busy || _trackedId is null || Stage == SetupStage.Ready && !_readFailed) continue;
                var expiry = (_issued ?? Active)?.ExpiresAt;
                var justExpired = Target is null && expiry <= DateTimeOffset.UtcNow && !_expired;
                if (justExpired)
                {
                    _expired = true;
                    _issued = null;
                    _confirmation = Confirmation.None;
                }
                var refresh = justExpired || ++ticks % 5 == 0 && (Stage != SetupStage.Ended || _readFailed);
                if (refresh) await InvokeAsync(RefreshAsync);
                if (refresh || Visible && ActiveCode is not null) await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private Task CreateAsync() => Stage == SetupStage.Connect && _trackedId is null && Gateway is not null
        ? MutateAsync(SetupApi.CreateExecutionEnrollmentAsync, creating: true) : Task.CompletedTask;
    private Task ApproveAsync() => Stage == SetupStage.Approve && Target is { } node &&
        !string.IsNullOrWhiteSpace(node.CertificateThumbprint)
        ? MutateAsync(ct => SetupApi.ApproveExecutionNodeAsync(node.Id, ct)) : Task.CompletedTask;

    private async Task MutateAsync(Func<CancellationToken, Task<ExecutionCapacityActionResponse>> send,
        bool creating = false, bool ending = false)
    {
        if (_busy || _readFailed) return;
        _busy = true;
        _revision++;
        _confirmation = Confirmation.None;
        _error = _feedback = null;
        try
        {
            var response = await send(_lifetime.Token);
            if (!response.Succeeded)
            {
                await ApplyAsync(response.Status);
                _error = response.Message;
                return;
            }
            if (creating)
            {
                if (response.Enrollment is not { } enrollment)
                {
                    _error = "The server didn’t return a connection request. Check existing setup before trying again.";
                    _readFailed = true;
                    return;
                }
                _trackedId = enrollment.Id;
                _issued = enrollment;
                await EnrollmentChanged.InvokeAsync(_trackedId);
            }
            if (ending)
            {
                Reset();
                _selection = SetupStage.Connect;
                await EnrollmentChanged.InvokeAsync(null);
                await FleetChanged.InvokeAsync();
            }
            await ApplyAsync(response.Status);
        }
        catch (Exception ex) when (IsRequestError(ex))
        {
            if (_lifetime.IsCancellationRequested) return;
            if (creating) _selection = SetupStage.Device;
            _readFailed = true;
            _error = "Couldn’t confirm the request. Check setup status before trying again.";
        }
        finally { _busy = false; }
    }

    private static bool IsRequestError(Exception ex) =>
        ex is HttpRequestException or ApiClientException or TaskCanceledException or System.Text.Json.JsonException;

    private string ConfirmationTitle => _confirmation switch
    {
        Confirmation.Revoke => "Revoke this code?",
        Confirmation.Reject => $"Reject {Target?.MachineName}?",
        _ => "Close setup?"
    };
    private string ConfirmationMessage => _confirmation switch
    {
        Confirmation.Revoke => "The current code will stop working immediately.",
        Confirmation.Reject => "This computer won’t join your fleet. You’ll need a new code to try again.",
        _ => "The code will remain active, but you won’t be able to view it again."
    };
    private string ConfirmationAction => _confirmation switch
    {
        Confirmation.Revoke => "Revoke code", Confirmation.Reject => "Reject computer", _ => "Close setup"
    };
    private void RequestRevoke() => _confirmation = Confirmation.Revoke;
    private void RequestReject() => _confirmation = Confirmation.Reject;
    private void ClearConfirmation() => _confirmation = Confirmation.None;
    private Task ConfirmAsync() => _confirmation switch
    {
        Confirmation.Revoke when ActiveCode is { } code => MutateAsync(ct => SetupApi.RevokeExecutionEnrollmentAsync(code.Id, ct), ending: true),
        Confirmation.Reject when Stage == SetupStage.Approve && Target is { } node =>
            MutateAsync(ct => SetupApi.RejectExecutionNodeAsync(node.Id, ct), ending: true),
        Confirmation.Close => HideAsync(),
        _ => Task.CompletedTask
    };

    private Task VisibilityChangedAsync(bool visible) => visible ? Task.CompletedTask : CloseAsync();
    private Task CloseAsync()
    {
        if (_busy) return Task.CompletedTask;
        if (_issued?.EnrollmentToken is not null)
        {
            _confirmation = Confirmation.Close;
            return Task.CompletedTask;
        }
        return HideAsync();
    }

    private Task HideAsync()
    {
        _issued = null;
        _feedback = null;
        ClearConfirmation();
        return VisibleChanged.InvokeAsync(false);
    }

    private async Task RestartAsync()
    {
        Reset();
        await EnrollmentChanged.InvokeAsync(null);
        await RefreshAsync();
    }

    private async Task FinishAsync()
    {
        var added = Stage == SetupStage.Ready ? Target?.Id : null;
        await HideAsync();
        Reset();
        await EnrollmentChanged.InvokeAsync(null);
        if (added is Guid id) await Completed.InvokeAsync(id);
    }

    private Task CopyAsync(string value, string label) => BrowserActionAsync("copyText", $"{label} copied.", value);
    private async Task BrowserActionAsync(string method, string success, params object[] args)
    {
        try
        {
            var module = await ModuleAsync();
            await module.InvokeVoidAsync(method, args);
            _feedback = success;
        }
        catch (JSException) { _feedback = "The browser blocked this action. Copy the text manually."; }
    }

    private string InstallCommand(string controlPlaneUrl) => _platform switch
    {
        "windows" => $"& \"$env:ProgramFiles\\CSweet\\Office\\Install-CSweetOffice.ps1\" -PayloadRoot \"$env:ProgramFiles\\CSweet\\Office\\payload\" -ControlPlaneUrl '{PowerShellQuote(controlPlaneUrl)}'",
        "linux" => $"sudo /usr/sbin/csweet-configure-office '{UnixQuote(controlPlaneUrl)}'",
        "macos" => MacOfficeCommand.Format(controlPlaneUrl, _status?.Packages?.ControlPlaneCertificateSha256),
        _ => string.Empty
    };

    private static string PowerShellQuote(string value) => value.Replace("'", "''", StringComparison.Ordinal);
    private static string UnixQuote(string value) => value.Replace("'", "'\"'\"'", StringComparison.Ordinal);

    private async Task DownloadInstructionsAsync(OfficePackageLinksResponse packages)
    {
        if (string.IsNullOrWhiteSpace(packages.ControlPlaneUrl)) return;
        var text = $"C-Sweet Office - {SelectedPlatform.Label}\n\n" +
                   $"1. Find the signed installer: {packages.InstallerFor(_platform) ?? "https://c-sweet.com/download#office"}\n" +
                   $"2. Verify the publisher signature, then install the package with the platform package installer.\n" +
                   $"3. Open C-Sweet Office, choose I have a connection code, and enter the gateway and code. On a headless computer, run:\n   {InstallCommand(packages.ControlPlaneUrl)}\n" +
                   "4. If prompted for a private TLS certificate, compare its SHA-256 fingerprint with the administrator-provided value and approve it only when they match.\n" +
                   "5. Paste the one-use enrollment token only when the installer prompts for it.\n" +
                   "6. Ask the C-Sweet administrator to verify and approve this machine.\n";
        await BrowserActionAsync("downloadText", "Instructions downloaded.", $"csweet-office-{_platform}.txt", text);
    }

    private async Task<IJSObjectReference> ModuleAsync() => _jsModule ??=
        await JS.InvokeAsync<IJSObjectReference>("import", "./_content/CSweet.UI/js/auth-security.js");

    public async ValueTask DisposeAsync()
    {
        _issued = null;
        _lifetime.Cancel();
        if (_watch is not null) await _watch;
        _lifetime.Dispose();
        if (_jsModule is not null)
        {
            try { await _jsModule.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }
}
