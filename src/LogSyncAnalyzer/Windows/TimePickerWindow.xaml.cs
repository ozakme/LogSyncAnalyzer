using System;
using System.Windows;

namespace LogSyncAnalyzer.Windows
{
    public partial class TimePickerWindow : Window
    {
        private int _hour, _minute, _second;

        public string SelectedTime { get; private set; } = "00:00:00";

        public TimePickerWindow(string initialTime)
        {
            InitializeComponent();
            SetInitialTime(initialTime);
        }

        private void SetInitialTime(string time)
        {
            if (TimeSpan.TryParse(time, out TimeSpan ts))
            {
                _hour = ts.Hours;
                _minute = ts.Minutes;
                _second = ts.Seconds;
            }
            UpdateDisplay();
        }

        private void UpdateDisplay()
        {
            TxtHour.Text = _hour.ToString("D2");
            TxtMinute.Text = _minute.ToString("D2");
            TxtSecond.Text = _second.ToString("D2");
        }

        // Saat (Hour)
        private void HourUp_Click(object sender, RoutedEventArgs e) { _hour = (_hour + 1) % 24; UpdateDisplay(); }
        private void HourDown_Click(object sender, RoutedEventArgs e) { _hour = (_hour - 1 + 24) % 24; UpdateDisplay(); }

        // Dakika (Minute)
        private void MinuteUp_Click(object sender, RoutedEventArgs e) { _minute = (_minute + 1) % 60; UpdateDisplay(); }
        private void MinuteDown_Click(object sender, RoutedEventArgs e) { _minute = (_minute - 1 + 60) % 60; UpdateDisplay(); }

        // Saniye (Second)
        private void SecondUp_Click(object sender, RoutedEventArgs e) { _second = (_second + 1) % 60; UpdateDisplay(); }
        private void SecondDown_Click(object sender, RoutedEventArgs e) { _second = (_second - 1 + 60) % 60; UpdateDisplay(); }

        private void TimeTextBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            e.Handled = !int.TryParse(e.Text, out _);
        }

        private void TimeTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox txt)
            {
                if (int.TryParse(txt.Text, out int val))
                {
                    if (txt.Name == "TxtHour") _hour = Math.Max(0, Math.Min(val, 23));
                    else if (txt.Name == "TxtMinute") _minute = Math.Max(0, Math.Min(val, 59));
                    else if (txt.Name == "TxtSecond") _second = Math.Max(0, Math.Min(val, 59));
                }
                UpdateDisplay();
            }
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            SelectedTime = $"{_hour:D2}:{_minute:D2}:{_second:D2}";
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
