using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using iMobileDevice;
using iMobileDevice.Usbmuxd;

namespace WinMirror60;

public class MainForm : Form
{
    private Label statusLabel;
    private Button connectBtn;
    private Button rotateBtn;
    private Panel videoHost;
    private Process? ffplayProc;
    private TcpListener? localProxy;
    private int rotationAngle = 0;
    private CancellationTokenSource? cts;

    public MainForm()
    {
        NativeLibraries.Load();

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
            await StartMirroringAsync();
        };

        bottomBar.Controls.Add(connectBtn);
        bottomBar.Controls.Add(rotateBtn);

        videoHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };

        Controls.Add(videoHost);
        Controls.Add(topBar);
        Controls.Add(bottomBar);

        FormClosing += (_, _) => CleanupProcesses();
        Shown += async (_, _) => await StartMirroringAsync();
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
            Arguments = $"-fflags nobuffer -flags low_delay -framedrop -strict experimental -f h264 -framerate 60 -window_title \"iPhone 60FPS USB Feed\" {vf} -i pipe:0",
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });

        await Task.Run(async () =>
        {
            var usbmuxd = LibiMobileDevice.Instance.Usbmuxd;
            byte[] lenBuf = new byte[4];

            while (!token.IsCancellationRequested)
            {
                try
                {
                    int count = 0;
                    usbmuxd.usbmuxd_get_device_list(out var devices, ref count);
                    if (count == 0)
                    {
                        usbmuxd.usbmuxd_device_list_free(devices);
                        await Task.Delay(500, token);
                        continue;
                    }

                    var dev = Marshal.PtrToStructure<UsbmuxdDeviceInfo>(devices);
                    uint handle = dev.handle;
                    usbmuxd.usbmuxd_device_list_free(devices);

                    int sfd = usbmuxd.usbmuxd_connect(handle, 2345);
                    if (sfd < 0)
                    {
                        await Task.Delay(500, token);
                        continue;
                    }

                    Invoke(() =>
                    {
                        statusLabel.ForeColor = Color.LightGreen;
                        statusLabel.Text = "USB LIVE • 60 FPS Hardware Stream";
                    });

                    var stdin = ffplayProc!.StandardInput.BaseStream;

                    while (!token.IsCancellationRequested)
                    {
                        if (!RecvExact(usbmuxd, sfd, lenBuf, 4)) break;
                        int packetLen = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
                        if (packetLen <= 0 || packetLen > 10_000_000) continue;

                        byte[] payload = new byte[packetLen];
                        if (!RecvExact(usbmuxd, sfd, payload, packetLen)) break;

                        await stdin.WriteAsync(payload, token);
                        await stdin.FlushAsync(token);
                    }

                    usbmuxd.usbmuxd_disconnect(sfd);
                }
                catch
                {
                    await Task.Delay(500, token);
                }
            }
        }, token);
    }

    private static bool RecvExact(IUsbmuxdApi api, int sfd, byte[] buffer, int length)
    {
        int total = 0;
        while (total < length)
        {
            uint recvBytes = 0;
            byte[] chunk = new byte[length - total];
            var err = api.usbmuxd_recv(sfd, chunk, (uint)chunk.Length, ref recvBytes);
            if (err != UsbmuxdError.Success || recvBytes == 0) return false;
            Buffer.BlockCopy(chunk, 0, buffer, total, (int)recvBytes);
            total += (int)recvBytes;
        }
        return true;
    }

    private void CleanupProcesses()
    {
        cts?.Cancel();
        try { localProxy?.Stop(); } catch { }
        try { ffplayProc?.Kill(true); } catch { }
    }

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
