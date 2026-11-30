using Resona.Services.Bluetooth;

namespace Resona.Services.Tests;

public sealed class DevBluetoothServiceTests
{
    [Fact]
    public async Task DisconnectAsync_MarksDeviceNotConnectedAndRaisesDisconnected()
    {
        using var service = new DevBluetoothService();
        var device = new BluetoothDevice("Speaker", "AA:BB:CC:DD:EE:FF", connected: true, paired: true);
        var disconnected = false;
        using var subscription = service.BluetoothDeviceDisconnected.Subscribe(_ => disconnected = true);

        await service.DisconnectAsync(device, TestContext.Current.CancellationToken);

        Assert.Equal(DeviceStatus.NotConnected, device.Status);
        Assert.True(disconnected);
    }
}
