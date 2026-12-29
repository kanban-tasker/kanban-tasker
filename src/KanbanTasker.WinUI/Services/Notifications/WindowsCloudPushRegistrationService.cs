using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Microsoft.Extensions.Configuration;
using Microsoft.Windows.PushNotifications;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;

namespace KanbanTasker.WinUI.Services.Notifications;

public sealed class WindowsCloudPushRegistrationService(
    IConfiguration configuration,
    IWorkspaceDataModeService dataModeService,
    IBackendSessionService backendSessionService,
    ISettingsService settings,
    ILoggerService logger,
    KanbanApiClient apiClient) : ICloudPushRegistrationService
{
    private const string DeviceIdSetting = "CloudPush.Windows.DeviceId";
    private const string LastChannelUriSetting = "CloudPush.Windows.LastChannelUri";
    private const string Provider = "wns";
    private const string DeviceType = "windows";
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RegisterOrRefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled() || !dataModeService.IsCloudMode)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!await IsSignedInAsync(cancellationToken))
            {
                return;
            }

            var objectId = ReadObjectId();
            if (objectId is null)
            {
                logger.Warn("Windows cloud push is enabled, but Notifications:CloudPush:WindowsObjectId is not configured.");
                return;
            }

            var channel = await TryCreateChannelAsync(objectId.Value, cancellationToken);
            if (channel is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(channel.Uri))
            {
                logger.Warn("Windows cloud push channel creation returned an empty channel URI.");
                return;
            }

            var deviceId = GetOrCreateDeviceId();
            await apiClient.RegisterNotificationPushEndpointAsync(new RegisterNotificationPushEndpointRequestDto
            {
                Provider = Provider,
                DeviceType = DeviceType,
                DeviceId = deviceId,
                Token = channel.Uri,
                UserAgent = "KanbanTasker.WinUI",
                Metadata = BuildMetadata(channel)
            }, cancellationToken);
            settings.Set(LastChannelUriSetting, channel.Uri);
            logger.Info("Windows cloud push endpoint registered.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Windows cloud push registration failed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UnregisterAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled())
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var deviceId = settings.Get(DeviceIdSetting, string.Empty);
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                return;
            }

            await apiClient.UnregisterNotificationPushEndpointAsync(new UnregisterNotificationPushEndpointRequestDto
            {
                Provider = Provider,
                DeviceId = deviceId
            }, cancellationToken);
            settings.Set(LastChannelUriSetting, string.Empty);
            logger.Info("Windows cloud push endpoint unregistered.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Windows cloud push unregister failed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void ClearLocalRegistrationState() =>
        settings.Set(LastChannelUriSetting, string.Empty);

    private bool IsEnabled() =>
        configuration.GetValue("Notifications:CloudPush:Enabled", true)
        && configuration.GetValue("Notifications:CloudPush:Windows:Enabled", false);

    private Guid? ReadObjectId()
    {
        var configured = configuration["Notifications:CloudPush:WindowsObjectId"];
        return Guid.TryParse(configured, out var objectId) ? objectId : null;
    }

    private async Task<bool> IsSignedInAsync(CancellationToken cancellationToken) =>
        await backendSessionService.GetCurrentUserAsync(cancellationToken) is not null;

    private string GetOrCreateDeviceId()
    {
        var deviceId = settings.Get(DeviceIdSetting, string.Empty);
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            return deviceId;
        }

        deviceId = Guid.NewGuid().ToString("N");
        settings.Set(DeviceIdSetting, deviceId);
        return deviceId;
    }

    private async Task<WindowsPushChannel?> TryCreateChannelAsync(Guid remoteId, CancellationToken cancellationToken)
    {
        if (!PushNotificationManager.IsSupported())
        {
            logger.Warn("Windows cloud push is enabled, but Windows push notifications are not supported on this device.");
            return null;
        }

        try
        {
            PushNotificationManager.Default.Register();
            var result = await PushNotificationManager.Default.CreateChannelAsync(remoteId).AsTask(cancellationToken);
            if (result.Status != PushNotificationChannelStatus.CompletedSuccess)
            {
                logger.Warn($"Windows cloud push channel creation failed with status {result.Status}.");
                return null;
            }

            return new WindowsPushChannel(result.Channel.Uri.ToString(), result.Channel.ExpirationTime);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (COMException ex)
        {
            logger.Warn($"Windows cloud push channel creation is unavailable. HResult=0x{ex.HResult:X8}; Message={ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Windows cloud push channel creation failed.");
            return null;
        }
    }

    private static Dictionary<string, string> BuildMetadata(WindowsPushChannel channel)
    {
        var metadata = new Dictionary<string, string>
        {
            ["channelExpiration"] = channel.ExpirationTime.ToString("O")
        };

        try
        {
            metadata["packageFamilyName"] = Package.Current.Id.FamilyName;
            metadata["packageName"] = Package.Current.Id.Name;
        }
        catch
        {
            // Package metadata is diagnostic only and may be unavailable in some dev launch modes.
        }

        return metadata;
    }

    private sealed record WindowsPushChannel(string Uri, DateTimeOffset ExpirationTime);
}
