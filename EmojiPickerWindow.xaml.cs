using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace QuickAI
{
    public partial class EmojiPickerWindow : Window
    {
        public string? SelectedEmoji { get; private set; }
        public EmojiPickerWindow()
        {
            InitializeComponent();
            PopulateEmojis();
        }
        // Build the emoji grid dynamically and return the selected character.
        private void PopulateEmojis()
        {
            string[] emojis = {
                "😀", "😃", "😄", "😁", "😆", "😅", "😂", "🤣", "🙂", "🙃",
                "🚗", "🚕", "🚙", "🚌", "🚎", "🏎️", "🚓", "🚑", "🚒", "🚐",
                "🐶", "🐱", "🐭", "🐹", "🐰", "🦊", "🐻", "🐼", "🐨", "🐯",
                "🦁", "🐮", "🐷", "🐸", "🐵", "🐔", "🐧", "🐦", "🐤", "🦆",
                "🏠", "🏡", "🏢", "🏣", "🏤", "🏥", "🏦", "🏨", "🏩", "🏪",
                "🌲", "🌳", "🌴", "🌵", "🌾", "🌿", "🍀", "🍁", "🍂", "🍃",
                "🐳", "🐋", "🐬", "🐟", "🐠", "🐡", "🦈", "🐙", "🐚", "🦀",
                "🦞", "🦐", "🦑", "🐢", "🐊", "🦦", "🦭", "🐸", "🦎", "🐍",
                "👶", "👦", "👧", "👨", "👩", "👴", "👵", "🧑", "🧔", "👱",
                "♈", "♉", "♊", "♋", "♌", "♍", "♎", "♏", "♐", "♑"
            };
            foreach (var emoji in emojis)
            {
                var btn = new TextBlock
                {
                    Text = emoji,
                    FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                var border = new Border 
                { 
                    Child = btn, 
                    Padding = new Thickness(4), 
                    CornerRadius = new CornerRadius(4) 
                };
                border.MouseEnter += (s, e) => border.Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
                border.MouseLeave += (s, e) => border.Background = null;
                border.MouseLeftButtonDown += (s, e) =>
                {
                    SelectedEmoji = emoji;
                    this.DialogResult = true;
                    this.Close();
                };
                EmojiGrid.Children.Add(border);
            }
        }
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}