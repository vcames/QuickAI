using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
namespace QuickAI
{
    public enum MessageBoxType { Info, Warning, Error, Confirm }
    public partial class CustomMessageBox : Window
    {
        // Configure the icon and available actions for the requested message type.
        public CustomMessageBox(string message, string title, MessageBoxType type)
        {
            InitializeComponent();
            this.Title = title;
            MessageText.Text = message;
            switch (type)
            {
                case MessageBoxType.Info:
                    IconText.Text = "ℹ️";
                    BtnOk.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)); // Blue
                    break;
                case MessageBoxType.Warning:
                    IconText.Text = "⚠️";
                    BtnOk.Background = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)); // Orange
                    break;
                case MessageBoxType.Error:
                    IconText.Text = "❌";
                    BtnOk.Background = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)); // Red
                    break;
                case MessageBoxType.Confirm:
                    IconText.Text = "❓";
                    BtnOk.Visibility = Visibility.Collapsed;
                    BtnYes.Visibility = Visibility.Visible;
                    BtnNo.Visibility = Visibility.Visible;
                    break;
            }
        }
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => this.DragMove();
        private void BtnOk_Click(object sender, RoutedEventArgs e) { this.DialogResult = true; this.Close(); }
        private void BtnYes_Click(object sender, RoutedEventArgs e) { this.DialogResult = true; this.Close(); }
        private void BtnNo_Click(object sender, RoutedEventArgs e) { this.DialogResult = false; this.Close(); }
        // Show the dialog with a visible owner, falling back when the requested owner is hidden.
        public static bool? Show(Window owner, string message, string title, MessageBoxType type)
        {
            var box = new CustomMessageBox(message, title, type);
            if (owner != null)
            {
                if (owner.IsVisible)
                {
                    box.Owner = owner;
                }
                else
                {
                    box.Owner = owner.Owner ?? Application.Current.MainWindow;
                }
            }
            return box.ShowDialog();
        }
    }
}