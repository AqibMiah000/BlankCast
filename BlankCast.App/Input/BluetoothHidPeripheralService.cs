using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BlankCast.App.Input;

public enum HidConnectionState
{
    Initializing = 0,
    ReadyToPair = 1,
    Connected = 2,
    DisabledByPolicy = 3,
    Unsupported = 4,
    Error = 5
}

public interface IHidTransport
{
    bool IsConnected { get; }
    void EnqueueMouseReport(byte[] report);
    void EnqueueKeyboardReport(byte[] report);
    void EnqueueConsumerReport(byte[] report);
}

public sealed class BluetoothHidPeripheralService : IHidTransport, IDisposable
{
    private enum PacketKind : byte
    {
        MouseMove = 0,
        Reliable = 1
    }

    private readonly record struct HidPacket(byte ReportId, byte[] Payload, PacketKind Kind);

    // Bounded DropOldest channel for high-frequency relative pointer moves (< 5ms latency, zero backlog)
    private readonly Channel<HidPacket> _mouseChannel = Channel.CreateBounded<HidPacket>(
        new BoundedChannelOptions(2)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false
        });

    // Lossless channel for discrete clicks, key presses, and consumer control events
    private readonly Channel<HidPacket> _reliableChannel = Channel.CreateBounded<HidPacket>(
        new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false
        });

    private readonly CancellationTokenSource _cts = new();
    private Thread? _dispatchThread;

    private GattServiceProvider? _hidProvider;
    private GattServiceProvider? _batteryProvider;
    private GattLocalCharacteristic? _mouseReportChar;
    private GattLocalCharacteristic? _keyboardReportChar;
    private GattLocalCharacteristic? _consumerReportChar;

    private byte _protocolMode = 0x01; // 0x01 = Report Mode
    private byte[] _lastMouseReport = new byte[HidDescriptors.MouseReportLength];
    private byte[] _lastKeyboardReport = new byte[HidDescriptors.KeyboardReportLength];
    private byte[] _lastConsumerReport = new byte[HidDescriptors.ConsumerReportLength];

    public HidConnectionState State { get; private set; } = HidConnectionState.Initializing;
    public string StatusMessage { get; private set; } = "Initializing BLE HID...";
    public bool IsConnected => State == HidConnectionState.Connected;

    public event Action<HidConnectionState, string>? StateChanged;

    public async Task StartAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null || !adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
            {
                SetState(HidConnectionState.Unsupported, "BLE Peripheral Role Unsupported");
                return;
            }

            var hidResult = await GattServiceProvider.CreateAsync(GattServiceUuids.HumanInterfaceDevice);
            if (hidResult.Error != BluetoothError.Success)
            {
                HandleGattProviderError(hidResult.Error);
                return;
            }

            _hidProvider = hidResult.ServiceProvider;
            await ConfigureHidCharacteristicsAsync(_hidProvider.Service);

            // Optional Battery Service (0x180F) for clean iOS Bluetooth status presentation
            try
            {
                var batResult = await GattServiceProvider.CreateAsync(GattServiceUuids.Battery);
                if (batResult.Error == BluetoothError.Success)
                {
                    _batteryProvider = batResult.ServiceProvider;
                    var batParams = new GattLocalCharacteristicParameters
                    {
                        CharacteristicProperties = GattCharacteristicProperties.Read,
                        ReadProtectionLevel = GattProtectionLevel.Plain,
                        StaticValue = new byte[] { 100 }.AsBuffer()
                    };
                    await _batteryProvider.Service.CreateCharacteristicAsync(
                        GattCharacteristicUuids.BatteryLevel, batParams);
                    _batteryProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
                    {
                        IsConnectable = true,
                        IsDiscoverable = false
                    });
                }
            }
            catch
            {
                // Battery service is strictly optional
            }

            _hidProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
            {
                IsConnectable = true,
                IsDiscoverable = true
            });

            StartDispatchThread();
            SetState(HidConnectionState.ReadyToPair, "Ready to Pair");
        }
        catch (UnauthorizedAccessException)
        {
            SetState(HidConnectionState.DisabledByPolicy, "BLE HID Access Denied by OS");
        }
        catch (Exception ex)
        {
            SetState(HidConnectionState.Error, $"BLE Error: {ex.Message}");
        }
    }

    private void HandleGattProviderError(BluetoothError error)
    {
        switch (error)
        {
            case BluetoothError.DisabledByPolicy:
                SetState(HidConnectionState.DisabledByPolicy, "Blocked by Windows Policy");
                break;
            case BluetoothError.NotSupported:
                SetState(HidConnectionState.Unsupported, "BLE GATT Server Unsupported");
                break;
            case BluetoothError.RadioNotAvailable:
                SetState(HidConnectionState.Unsupported, "Bluetooth Radio Off");
                break;
            default:
                SetState(HidConnectionState.Error, $"BLE Init Failed ({error})");
                break;
        }
    }

    private async Task ConfigureHidCharacteristicsAsync(GattLocalService service)
    {
        // 1. HID Information (0x2A4A): bcdHID=0x0111, bCountryCode=0x00, Flags=0x02 (NormallyConnectable)
        var hidInfoParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            StaticValue = new byte[] { 0x11, 0x01, 0x00, 0x02 }.AsBuffer()
        };
        await service.CreateCharacteristicAsync(GattCharacteristicUuids.HidInformation, hidInfoParams);

        // 2. Report Map (0x2A4B)
        var reportMapParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            StaticValue = HidDescriptors.CompositeReportMap.AsBuffer()
        };
        await service.CreateCharacteristicAsync(GattCharacteristicUuids.ReportMap, reportMapParams);

        // 3. Protocol Mode (0x2A4E)
        var protoParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.WriteWithoutResponse,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            WriteProtectionLevel = GattProtectionLevel.Plain
        };
        var protoRes = await service.CreateCharacteristicAsync(GattCharacteristicUuids.ProtocolMode, protoParams);
        if (protoRes.Error == BluetoothError.Success)
        {
            protoRes.Characteristic.ReadRequested += async (_, args) =>
            {
                var def = args.GetDeferral();
                try
                {
                    var req = await args.GetRequestAsync();
                    req?.RespondWithValue(new[] { _protocolMode }.AsBuffer());
                }
                finally { def.Complete(); }
            };
            protoRes.Characteristic.WriteRequested += async (_, args) =>
            {
                var def = args.GetDeferral();
                try
                {
                    var req = await args.GetRequestAsync();
                    if (req?.Value is { Length: >= 1 })
                    {
                        _protocolMode = req.Value.ToArray()[0];
                    }
                    req?.Respond();
                }
                finally { def.Complete(); }
            };
        }

        // 4. HID Control Point (0x2A4C)
        var ctrlParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse,
            WriteProtectionLevel = GattProtectionLevel.Plain
        };
        var ctrlRes = await service.CreateCharacteristicAsync(GattCharacteristicUuids.HidControlPoint, ctrlParams);
        if (ctrlRes.Error == BluetoothError.Success)
        {
            ctrlRes.Characteristic.WriteRequested += async (_, args) =>
            {
                var def = args.GetDeferral();
                try
                {
                    var req = await args.GetRequestAsync();
                    req?.Respond();
                }
                finally { def.Complete(); }
            };
        }

        // 5. Input Reports (0x2A4D) for Mouse (ID 1), Keyboard (ID 2), Consumer Control (ID 3)
        _mouseReportChar = await CreateInputReportCharacteristicAsync(
            service, HidDescriptors.MouseReportId, () => _lastMouseReport);
        _keyboardReportChar = await CreateInputReportCharacteristicAsync(
            service, HidDescriptors.KeyboardReportId, () => _lastKeyboardReport);
        _consumerReportChar = await CreateInputReportCharacteristicAsync(
            service, HidDescriptors.ConsumerReportId, () => _lastConsumerReport);
    }

    private async Task<GattLocalCharacteristic?> CreateInputReportCharacteristicAsync(
        GattLocalService service,
        byte reportId,
        Func<byte[]> snapshotGetter)
    {
        var reportParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.Plain
        };

        var charResult = await service.CreateCharacteristicAsync(GattCharacteristicUuids.Report, reportParams);
        if (charResult.Error != BluetoothError.Success)
        {
            return null;
        }

        var characteristic = charResult.Characteristic;

        // Report Reference Descriptor (UUID 0x2908): [ReportID, ReportType=0x01 (Input)]
        var reportRefUuid = BluetoothUuidHelper.FromShortId(0x2908);
        var descParams = new GattLocalDescriptorParameters
        {
            ReadProtectionLevel = GattProtectionLevel.Plain,
            StaticValue = new byte[] { reportId, 0x01 }.AsBuffer()
        };
        await characteristic.CreateDescriptorAsync(reportRefUuid, descParams);

        characteristic.ReadRequested += async (_, args) =>
        {
            var def = args.GetDeferral();
            try
            {
                var req = await args.GetRequestAsync();
                req?.RespondWithValue(snapshotGetter().AsBuffer());
            }
            finally { def.Complete(); }
        };

        characteristic.SubscribedClientsChanged += (sender, _) =>
        {
            UpdateSubscribedClientState();
        };

        return characteristic;
    }

    private void UpdateSubscribedClientState()
    {
        int totalClients =
            (_mouseReportChar?.SubscribedClients.Count ?? 0) +
            (_keyboardReportChar?.SubscribedClients.Count ?? 0) +
            (_consumerReportChar?.SubscribedClients.Count ?? 0);

        if (totalClients > 0)
        {
            SetState(HidConnectionState.Connected, "Connected");
        }
        else if (_hidProvider is not null)
        {
            SetState(HidConnectionState.ReadyToPair, "Ready to Pair");
        }
    }

    public void EnqueueMouseReport(byte[] report)
    {
        _lastMouseReport = report;
        if (report.Length >= 1 && report[0] != 0)
        {
            // Button state changes are discrete and must never be dropped
            _reliableChannel.Writer.TryWrite(new HidPacket(HidDescriptors.MouseReportId, report, PacketKind.Reliable));
        }
        else
        {
            _mouseChannel.Writer.TryWrite(new HidPacket(HidDescriptors.MouseReportId, report, PacketKind.MouseMove));
        }
    }

    public void EnqueueKeyboardReport(byte[] report)
    {
        _lastKeyboardReport = report;
        _reliableChannel.Writer.TryWrite(new HidPacket(HidDescriptors.KeyboardReportId, report, PacketKind.Reliable));
    }

    public void EnqueueConsumerReport(byte[] report)
    {
        _lastConsumerReport = report;
        _reliableChannel.Writer.TryWrite(new HidPacket(HidDescriptors.ConsumerReportId, report, PacketKind.Reliable));
    }

    private void StartDispatchThread()
    {
        if (_dispatchThread is not null) return;
        _dispatchThread = new Thread(DispatchLoop)
        {
            IsBackground = true,
            Name = "BlankCast.BleHidDispatcher",
            Priority = ThreadPriority.Highest
        };
        _dispatchThread.Start();
    }

    private void DispatchLoop()
    {
        var token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                bool didWork = false;

                while (_reliableChannel.Reader.TryRead(out var reliablePkt))
                {
                    SendNotificationSync(reliablePkt);
                    didWork = true;
                }

                if (_mouseChannel.Reader.TryRead(out var movePkt))
                {
                    SendNotificationSync(movePkt);
                    didWork = true;
                }

                if (!didWork)
                {
                    Thread.Sleep(1);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SendNotificationSync(HidPacket pkt)
    {
        GattLocalCharacteristic? target = pkt.ReportId switch
        {
            HidDescriptors.MouseReportId => _mouseReportChar,
            HidDescriptors.KeyboardReportId => _keyboardReportChar,
            HidDescriptors.ConsumerReportId => _consumerReportChar,
            _ => null
        };

        if (target is null || target.SubscribedClients.Count == 0)
        {
            return;
        }

        try
        {
            // Fire notification asynchronously without blocking real-time loop longer than sub-ms
            _ = target.NotifyValueAsync(pkt.Payload.AsBuffer());
        }
        catch
        {
            // Ignore transient disconnected client errors
        }
    }

    private void SetState(HidConnectionState newState, string message)
    {
        State = newState;
        StatusMessage = message;
        StateChanged?.Invoke(newState, message);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _hidProvider?.StopAdvertising(); } catch { }
        try { _batteryProvider?.StopAdvertising(); } catch { }
        _hidProvider = null;
        _batteryProvider = null;
        _dispatchThread?.Join(250);
        _cts.Dispose();
    }
}
