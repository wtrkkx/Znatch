using System.Net.Sockets;

namespace Znatch;

// Tor tabs ride on a Tor that is already running (Tor Browser: 9150, tor service: 9050).
// Znatch never downloads or starts Tor itself.
public static class Tor
{
    public static async Task<int> FindPortAsync()
    {
        int[] ports = Settings.Current.TorPort > 0 ? [Settings.Current.TorPort] : [9150, 9050];
        foreach (var p in ports)
            if (await Listening(p)) return p;
        return 0;
    }

    static async Task<bool> Listening(int port)
    {
        using var c = new TcpClient();
        try
        {
            var connect = c.ConnectAsync("127.0.0.1", port);
            return await Task.WhenAny(connect, Task.Delay(400)) == connect && c.Connected;
        }
        catch (SocketException) { return false; }
    }

    // Chromium through Tor: everything over SOCKS5 (remote DNS), no direct DNS lookups, no WebRTC leaks of the real IP
    public static string BrowserArgs(int port) =>
        $"--proxy-server=socks5://127.0.0.1:{port} " +
        "--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\" " +
        "--force-webrtc-ip-handling-policy=disable_non_proxied_udp --webrtc-ip-handling-policy=disable_non_proxied_udp " +
        MainWindow.EngineArgs;
}
