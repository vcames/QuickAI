using System.Windows;
using System.Threading.Tasks;
namespace QuickAI
{
    public partial class HelpWindow : Window
    {
        public HelpWindow()
        {
            InitializeComponent();
        }
        // Open the related settings dialog and report when model configuration was saved.
        private void Config_Click(object sender, RoutedEventArgs e)
        {
            var configWin = new ModelConfigWindow { Owner = this };
            if (configWin.ShowDialog() == true)
            {
                this.DialogResult = true;
            }
        }
        private void RagSettings_Click(object sender, RoutedEventArgs e)
        {
            var ragWin = new RagSettingsWindow { Owner = this };
            ragWin.ShowDialog();
        }
        // Edit per-model unit prices used by the token dashboard.
        private void Price_Click(object sender, RoutedEventArgs e)
        {
            var priceWin = new ModelPriceWindow { Owner = this };
            priceWin.ShowDialog();
        }
        // Check the release server for a newer build. Never runs at startup.
        private void Update_Click(object sender, RoutedEventArgs e)
        {
            var updateWin = new UpdateWindow { Owner = this };
            updateWin.ShowDialog();
        }
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
            this.Close();
        }
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
        private async void ResetSession_Click(object sender, RoutedEventArgs e)
        {
            // Delegate session reset to the main window so its save and cleanup flow stays centralized.
            if (Owner is MainWindow mainWindow)
            {
                await mainWindow.ResetToDefaultAsync();
                this.Close();
            }
        }
        private async void ShowWelcomeGuide_Click(object sender, RoutedEventArgs e)
        {
            if (Owner is MainWindow mainWindow)
            {
                await mainWindow.ShowWelcomeGuideAsync();
                this.Close();
            }
        }
        private void AgentPermissions_Click(object sender, RoutedEventArgs e)
        {
            var agentWin = new AgentPermissionWindow { Owner = this };
            if (agentWin.ShowDialog() == true)
            {
                if (this.Owner is MainWindow mainWin)
                {
                    mainWin.ReloadAgentConfiguration();
                }
            }
        }
        private void TokenUsage_Click(object sender, RoutedEventArgs e)
        {
            // Own the usage service for the lifetime of the statistics window.
            var workDir = "Chatlogs"; 
            var service = new QuickAI.Services.TokenUsageService(workDir);
            var tokenWindow = new TokenUsageWindow(service, this) { Owner = this };
            tokenWindow.ShowDialog();
            service.Dispose();
        }
    }
}