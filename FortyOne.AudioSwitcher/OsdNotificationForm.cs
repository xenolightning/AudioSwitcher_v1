using System;
using System.Drawing;
using System.Windows.Forms;

namespace FortyOne.AudioSwitcher
{
    /// <summary>
    /// A minimalist on-screen display notification that appears briefly when audio devices are switched.
    /// </summary>
    public class OsdNotificationForm : Form
    {
        private readonly Timer _fadeTimer;
        private readonly Timer _displayTimer;
        private readonly Label _deviceNameLabel;
        private readonly Label _deviceTypeLabel;
        private double _opacity = 1.0;
        private const int DisplayDurationMs = 2000;
        private const int FadeIntervalMs = 50;
        private const double FadeStep = 0.1;

        public OsdNotificationForm()
        {
            // Form setup - borderless, topmost, non-focusable
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(32, 32, 32);
            Size = new Size(300, 80);
            Opacity = 0.95;

            // Position in bottom-right corner above taskbar
            var workingArea = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(
                workingArea.Right - Width - 20,
                workingArea.Bottom - Height - 20
            );

            // Device type label (e.g., "Playback Device")
            _deviceTypeLabel = new Label
            {
                AutoSize = false,
                Size = new Size(280, 20),
                Location = new Point(10, 10),
                ForeColor = Color.Gray,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(_deviceTypeLabel);

            // Device name label
            _deviceNameLabel = new Label
            {
                AutoSize = false,
                Size = new Size(280, 40),
                Location = new Point(10, 30),
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 12f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(_deviceNameLabel);

            // Display timer - how long to show before fading
            _displayTimer = new Timer { Interval = DisplayDurationMs };
            _displayTimer.Tick += DisplayTimer_Tick;

            // Fade timer - controls fade out animation
            _fadeTimer = new Timer { Interval = FadeIntervalMs };
            _fadeTimer.Tick += FadeTimer_Tick;

            // Allow click-through
            SetClickThrough();
        }

        /// <summary>
        /// Shows a notification for the specified device.
        /// </summary>
        /// <param name="deviceName">Name of the audio device</param>
        /// <param name="isPlayback">True for playback device, false for recording device</param>
        public void ShowNotification(string deviceName, bool isPlayback)
        {
            // Stop any existing timers
            _fadeTimer.Stop();
            _displayTimer.Stop();

            // Reset opacity
            _opacity = 1.0;
            Opacity = 0.95;

            // Set labels
            _deviceTypeLabel.Text = isPlayback ? "Playback Device" : "Recording Device";
            _deviceNameLabel.Text = deviceName;

            // Reposition in case screen resolution changed
            var workingArea = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(
                workingArea.Right - Width - 20,
                workingArea.Bottom - Height - 20
            );

            // Show and start display timer
            Show();
            _displayTimer.Start();
        }

        private void DisplayTimer_Tick(object sender, EventArgs e)
        {
            _displayTimer.Stop();
            _fadeTimer.Start();
        }

        private void FadeTimer_Tick(object sender, EventArgs e)
        {
            _opacity -= FadeStep;
            if (_opacity <= 0)
            {
                _fadeTimer.Stop();
                Hide();
                _opacity = 1.0;
            }
            else
            {
                Opacity = _opacity * 0.95;
            }
        }

        private void SetClickThrough()
        {
            // Make the form click-through so it doesn't interfere with user input
            int initialStyle = NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLong(Handle, NativeMethods.GWL_EXSTYLE,
                initialStyle | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // Make click-through and tool window (doesn't appear in Alt+Tab)
                cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fadeTimer?.Dispose();
                _displayTimer?.Dispose();
                _deviceNameLabel?.Dispose();
                _deviceTypeLabel?.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// Native methods for window styling
        /// </summary>
        private static class NativeMethods
        {
            public const int GWL_EXSTYLE = -20;
            public const int WS_EX_TRANSPARENT = 0x00000020;
            public const int WS_EX_LAYERED = 0x00080000;
            public const int WS_EX_TOOLWINDOW = 0x00000080;

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        }
    }
}
