using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WinMirror60;

public class MainForm : Form
{
    private Label statusLabel;
    private Button connectBtn;
    private Button rotateBtn;
    private Panel videoHost;
    private Process? iproxyProc;
    private Process? ffplayProc;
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

        string baseDir = AppContext.BaseDirectory;
        string iproxyPath = Path.Combine(baseDir, "iproxy.exe");
        string ffplayPath = Path.Combine(baseDir, "ffplay.exe");

        if (!File.Exists(iproxyPath) || !File.Exists(ffplayPath))
        {
            statusLabel.ForeColor = Color.OrangeRed;
            statusLabel.Text = "Missing iproxy.exe or ffplay.exe in app folder!";
            return;
        }

        // 1. Start USB tunnel (Local Windows 2345 -> iPhone 2345)
        iproxyProc = Process.Start(new ProcessStartInfo
        {
            FileName = iproxyPath,
            Arguments = "2345 2345",
            CreateNoWindow = true,
            UseShellExecute = false
        });

        statusLabel.ForeColor = Color.Gold;
        statusLabel.Text = "Tunnel active. Tap 'Start Mirror' on iPhone...";

        // 2. Start low-latency Direct3D11 ffplay receiver reading raw H.264 from stdin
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
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var client = new TcpClient();
                    client.NoDelay = true;
                    await client.ConnectAsync("127.0.0.1", 2345, token);

                    Invoke(() =>
                    {
                        statusLabel.ForeColor = Color.LightGreen;
                        statusLabel.Text = "USB LIVE • 60 FPS Hardware Stream";
                    });

                    using var netStream = client.GetStream();
                    var stdin = ffplayProc!.StandardInput.BaseStream;
                    byte[] lenBuf = new byte[4];

                    while (!token.IsCancellationRequested)
                    {
                        int readLen = 0;
                        while (readLen < 4)
                        {
                            int r = await netStream.ReadAsync(lenBuf.AsMemory(readLen, 4 - readLen), token);
                            if (r == 0) throw new EndOfStreamException();
                            readLen += r;
                        }

                        int packetLen = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
                        if (packetLen <= 0 || packetLen > 10_000_000) continue;

                        byte[] payload = new byte[packetLen];
                        int totalRead = 0;
                        while (totalRead < packetLen)
                        {
                            int r = await netStream.ReadAsync(payload.AsMemory(totalRead, packetLen - totalRead), token);
                            if (r == 0) throw new EndOfStreamException();
                            totalRead += r;
                        }

                        await stdin.WriteAsync(payload, token);
                        await stdin.FlushAsync(token);
                    }
                }
                catch
                {
                    await Task.Delay(500, token);
                }
            }
        }, token);
    }

    private void CleanupProcesses()
    {
        cts?.Cancel();
        try { ffplayProc?.Kill(true); } catch { }
        try { iproxyProc?.Kill(true); } catch { }
    }

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
