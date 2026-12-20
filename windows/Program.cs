using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WinMirror60;

public class MainForm : Form
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_SYSMENU = 0x00080000;

    private Label statusLabel;
    private Button connectBtn;
    private Button rotateBtn;
    private Panel videoHost;
    private Process? ffplayProc;
    private IntPtr ffplayHwnd = IntPtr.Zero;
    private int rotationAngle = 0;
    private CancellationTokenSource? cts;

    public MainForm()
    {
        Text = "WinMirror60 — iOS USB 60FPS Receiver";
        Size = new Size(460, 820);
        BackColor = Color.FromArgb(18, 18, 22);
        ForeColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;

        var topBar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(28, 28, 34) };
        statusLabel = new Label
        {
            Text = "USB: Waiting for iPhone (Port 2345)...",
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 0, 0),
            Font = new Font("Segoe UI", 10, FontStyle.Bold),
            ForeColor = Color.LightGreen
        };
        topBar.Controls.Add(statusLabel);

        var bottomBar = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Color.FromArgb(28, 28, 34) };
        connectBtn = new Button
        {
            Text = "Connect USB",
            Width = 120,
            Height = 32,
            Left = 12,
            Top = 8,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.DodgerBlue,
            ForeColor = Color.White
        };
        connectBtn.Click += async (_, _) => await StartMirroringAsync();

        rotateBtn = new Button
        {
            Text = "Rotate 90°",
            Width = 110,
            Height = 32,
            Left = 142,
            Top = 8,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(50, 50, 60),
            ForeColor = Color.White
        };
        rotateBtn.Click += async (_, _) =>
        {
            rotationAngle = (rotationAngle + 90) % 360;
            if (rotationAngle == 90 || rotationAngle == 270)
            {
                Size = new Size(920, 520);
            }
            else
            {
                Size = new Size(460, 820);
            }
            await StartMirroringAsync();
        };

        bottomBar.Controls.Add(connectBtn);
        bottomBar.Controls.Add(rotateBtn);

        videoHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
        videoHost.Resize += (_, _) => ResizeEmbeddedVideo();

        Controls.Add(videoHost);
        Controls.Add(topBar);
        Controls.Add(bottomBar);

        FormClosing += (_, _) => CleanupProcesses();
        Shown += async (_, _) => await StartMirroringAsync();
    }

    private void ResizeEmbeddedVideo()
    {
        if (ffplayHwnd != IntPtr.Zero && videoHost.Width > 0 && videoHost.Height > 0)
        {
            MoveWindow(ffplayHwnd, 0, 0, videoHost.Width, videoHost.Height, true);
        }
    }

    private async Task EmbedFfplayWindowAsync(Process proc, CancellationToken token)
    {
        while (!token.IsCancellationRequested && !proc.HasExited)
        {
            proc.Refresh();
            if (proc.MainWindowHandle != IntPtr.Zero)
            {
                ffplayHwnd = proc.MainWindowHandle;
                BeginInvoke(() =>
                {
                    if (ffplayHwnd == IntPtr.Zero || videoHost.IsDisposed) return;
                    int style = GetWindowLong(ffplayHwnd, GWL_STYLE);
                    style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
                    SetWindowLong(ffplayHwnd, GWL_STYLE, style);
                    SetParent(ffplayHwnd, videoHost.Handle);
                    ResizeEmbeddedVideo();
                });
                break;
            }
            await Task.Delay(50, token);
        }
    }

    private async Task StartMirroringAsync()
    {
        CleanupProcesses();
        cts = new CancellationTokenSource();
        var token = cts.Token;

        string ffplayPath = Path.Combine(AppContext.BaseDirectory, "ffplay.exe");
        if (!File.Exists(ffplayPath))
        {
            statusLabel.ForeColor = Color.OrangeRed;
            statusLabel.Text = "Missing ffplay.exe in app folder!";
            return;
        }

        statusLabel.ForeColor = Color.Gold;
        statusLabel.Text = "Plug in iPhone via USB & tap 'Start Mirror'...";

        string vf = rotationAngle switch
        {
            90 => "-vf transpose=1",
            180 => "-vf transpose=1,transpose=1",
            270 => "-vf transpose=2",
            _ => ""
        };

        ffplayProc = Process.Start(new ProcessStartInfo
        {
            FileName = ffplayPath,
            Arguments = $"-noborder -x {videoHost.Width} -y {videoHost.Height} -fflags nobuffer -flags low_delay -framedrop -strict experimental -f h264 -framerate 60 -window_title \"iPhone 60FPS USB Feed\" {vf} -i pipe:0",
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (ffplayProc != null)
        {
            _ = EmbedFfplayWindowAsync(ffplayProc, token);
        }

        try
        {
            await Task.Run(async () =>
            {
                byte[] lenBuf = new byte[4];

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        int deviceId = await FindConnectedUsbDeviceIdAsync(token);
                        if (deviceId <= 0)
                        {
                            await Task.Delay(500, token);
                            continue;
                        }

                        using var muxClient = await ConnectToDevicePortAsync(deviceId, 2345, token);
                        if (muxClient == null)
                        {
                            await Task.Delay(500, token);
                            continue;
                        }

                        UpdateStatus("USB LIVE (Device #" + deviceId + ") • 60 FPS Stream", Color.LightGreen);

                        var netStream = muxClient.GetStream();
                        var stdin = ffplayProc!.StandardInput.BaseStream;

                        while (!token.IsCancellationRequested)
                        {
                            await ReadExactAsync(netStream, lenBuf, 4, token);
                            int packetLen = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
                            if (packetLen <= 0 || packetLen > 10_000_000) continue;

                            byte[] payload = new byte[packetLen];
                            await ReadExactAsync(netStream, payload, packetLen, token);

                            await stdin.WriteAsync(payload, token);
                            await stdin.FlushAsync(token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        UpdateStatus("Waiting for iPhone USB broadcast...", Color.Gold);
                        try { await Task.Delay(500, token); } catch (OperationCanceledException) { break; }
                    }
                }
            }, token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void UpdateStatus(string text, Color color)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                statusLabel.ForeColor = color;
                statusLabel.Text = text;
            });
        }
        catch { }
    }

    private static async Task<int> FindConnectedUsbDeviceIdAsync(CancellationToken token)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", 27015, token);
        var stream = client.GetStream();

        string listPlist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>MessageType</key>
                <string>ListDevices</string>
                <key>ClientVersionString</key>
                <string>WinMirror60</string>
                <key>ProgName</key>
                <string>WinMirror60</string>
            </dict>
            </plist>
            """;

        await SendMuxPacketAsync(stream, 1, listPlist, token);
        string response = await ReadMuxPlistAsync(stream, token);

        var match = Regex.Match(response, @"<key>DeviceID</key>\s*<integer>(\d+)</integer>");
        return match.Success ? int.Parse(match.Groups[1].Value) : -1;
    }

    private static async Task<TcpClient?> ConnectToDevicePortAsync(int deviceId, ushort port, CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync("127.0.0.1", 27015, token);
        var stream = client.GetStream();

        ushort portNetworkOrder = (ushort)((port >> 8) | (port << 8));
        string connectPlist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>MessageType</key>
                <string>Connect</string>
                <key>ClientVersionString</key>
                <string>WinMirror60</string>
                <key>ProgName</key>
                <string>WinMirror60</string>
                <key>DeviceID</key>
                <integer>{deviceId}</integer>
                <key>PortNumber</key>
                <integer>{portNetworkOrder}</integer>
            </dict>
            </plist>
            """;

        await SendMuxPacketAsync(stream, 2, connectPlist, token);
        string response = await ReadMuxPlistAsync(stream, token);

        if (response.Contains("<key>Number</key>") && response.Contains("<integer>0</integer>"))
        {
            return client;
        }

        client.Dispose();
        return null;
    }

    private static async Task SendMuxPacketAsync(NetworkStream stream, uint tag, string xml, CancellationToken token)
    {
        byte[] body = Encoding.UTF8.GetBytes(xml);
        byte[] header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), (uint)(16 + body.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), tag);

        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    private static async Task<string> ReadMuxPlistAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] header = new byte[16];
        await ReadExactAsync(stream, header, 16, token);
        int totalLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        int bodyLen = totalLen - 16;
        if (bodyLen <= 0) return string.Empty;

        byte[] body = new byte[bodyLen];
        await ReadExactAsync(stream, body, bodyLen, token);
        return Encoding.UTF8.GetString(body);
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken token)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), token);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    private void CleanupProcesses()
    {
        ffplayHwnd = IntPtr.Zero;
        try { cts?.Cancel(); } catch { }
        try { ffplayProc?.Kill(true); } catch { }
    }

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
