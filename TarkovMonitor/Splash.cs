using Microsoft.Win32;
using System.Diagnostics;
using System.Drawing.Imaging;
using Microsoft.Web.WebView2.Core;
using TarkovMonitor;

// https://stackoverflow.com/a/61332356
class Splash : Form
{
    private float _opacity = 1.0f;
    public Bitmap? BackgroundBitmap;

    private System.Timers.Timer splashTimer = new System.Timers.Timer();

    private float LayeredOpacity
    {
        get
        {
            return _opacity;
        }
        set
        {
            _opacity = value;
            if (BackgroundBitmap != null)
            {
				SelectBitmap(BackgroundBitmap);
			}
        }
    }

    public Splash(Bitmap bitmap, int splashTime)
    {
        // Window settings
        this.TopMost = true;
        this.ShowInTaskbar = false;
        this.Size = bitmap.Size;
        this.StartPosition = FormStartPosition.Manual;
        this.Top = (Screen.PrimaryScreen.Bounds.Height - this.Height) / 2;
        this.Left = (Screen.PrimaryScreen.Bounds.Width - this.Width) / 2;
        if (splashTime > 1)
		{
			// Must be called before setting bitmap
			this.BackgroundBitmap = bitmap;
			this.SelectBitmap(BackgroundBitmap);
		}
		this.BackColor = Color.Red;

		// Set current working directory to executable location
		Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);

        // Install webview2 runtime if it is not already
        if (!IsWebView2RuntimeAvailable()) InstallWebview2Runtime();

		splashTimer = new System.Timers.Timer(splashTime);
		splashTimer.AutoReset = false;
		splashTimer.Elapsed += (sender, e) =>
		{
			this.Invoke((MethodInvoker)delegate
			{
				this.Close();
			});
		};
		splashTimer.Start();
	}

    private static bool IsWebView2RuntimeAvailable()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(
                CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return false;
        }
    }

    private static void InstallWebview2Runtime()
    {
        var installerPath = Path.Combine(
            Path.GetTempPath(),
            "TarkovMonitor-MicrosoftEdgeWebview2Setup.exe");
        try
        {
            using var client = new HttpClient();
            using var response = client.GetAsync(
                "https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();

            using (var source = response.Content.ReadAsStream())
            using (var destination = File.Create(installerPath))
            {
                source.CopyTo(destination);
            }

            var startInfo = new ProcessStartInfo
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                FileName = installerPath,
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = "/install",
            };
            using var installer = Process.Start(startInfo);
            installer?.WaitForExit();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not install WebView2: {ex.Message}");
        }
        finally
        {
            try
            {
                File.Delete(installerPath);
            }
            catch
            {
            }
        }
    }

    // Sets the current bitmap
    public void SelectBitmap(Bitmap bitmap)
    {
        // Does this bitmap contain an alpha channel?   
        if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
        {
            throw new ApplicationException("The bitmap must be 32bpp with alpha-channel.");
        }
        // Get device contexts   
        IntPtr screenDc = SplashAPIHelp.GetDC(IntPtr.Zero);
        IntPtr memDc = SplashAPIHelp.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr hOldBitmap = IntPtr.Zero;
        try
        {
            // Get handle to the new bitmap and select it into the current device context      
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            hOldBitmap = SplashAPIHelp.SelectObject(memDc, hBitmap);
            // Set parameters for layered window update      
            SplashAPIHelp.Size newSize = new SplashAPIHelp.Size(bitmap.Width, bitmap.Height);
            // Size window to match bitmap      
            SplashAPIHelp.Point sourceLocation = new SplashAPIHelp.Point(0, 0);
            SplashAPIHelp.Point newLocation = new SplashAPIHelp.Point(this.Left, this.Top);
            // Same as this window      
            SplashAPIHelp.BLENDFUNCTION blend = new SplashAPIHelp.BLENDFUNCTION();
            blend.BlendOp = SplashAPIHelp.AC_SRC_OVER;
            // Only works with a 32bpp bitmap      
            blend.BlendFlags = 0; // Always 0   
            blend.SourceConstantAlpha = (byte)(LayeredOpacity * 255); // Set to 255 for per-pixel alpha values
            blend.AlphaFormat = SplashAPIHelp.AC_SRC_ALPHA;
            // Only works when the bitmap contains an alpha channel      
            // Update the window      
            SplashAPIHelp.UpdateLayeredWindow(Handle, screenDc, ref newLocation, ref newSize, memDc, ref sourceLocation, 0, ref blend, SplashAPIHelp.ULW_ALPHA);
        }
        finally
        {
            // Release device context      
            SplashAPIHelp.ReleaseDC(IntPtr.Zero, screenDc);
            if (hBitmap != IntPtr.Zero)
            {
                SplashAPIHelp.SelectObject(memDc, hOldBitmap);
                SplashAPIHelp.DeleteObject(hBitmap);
                // Remove bitmap resources      
            }
            SplashAPIHelp.DeleteDC(memDc);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            // Add the layered extended style (WS_EX_LAYERED) to this window      
            CreateParams createParams = base.CreateParams;
            createParams.ExStyle |= SplashAPIHelp.WS_EX_LAYERED;
            return createParams;
        }
    }

    // Let Windows drag this window for us (thinks its hitting the title bar of the window)
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == SplashAPIHelp.WM_NCHITTEST)
        {
            // Tell Windows that the user is on the title bar (caption)      
            message.Result = (IntPtr)SplashAPIHelp.HTCAPTION;
        }
        else
        {
            base.WndProc(ref message);
        }
    }
}
