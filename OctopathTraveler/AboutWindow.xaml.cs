using System.Windows;
using System.Windows.Input;

namespace OctopathTraveler
{
    /// <summary>
    /// AboutWindow.xaml の相互作用ロジック
    /// </summary>
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
            LabelSource1.Content = string.Format(Properties.Resources.AboutDataSource, 1);
            LabelSource2.Content = string.Format(Properties.Resources.AboutDataSource, 2);
            LabelSource3.Content = string.Format(Properties.Resources.AboutDataSource, 3);
            Responsive.FreeSizeOnceShown(this);
        }

        private void LabelBase1_MouseDown(object sender, MouseButtonEventArgs e)
        {
            OpenURL("https://github.com/LoneWindG/OctopathTraveler-SaveDataEditor");
        }

        private void LabelBase2_MouseDown(object sender, MouseButtonEventArgs e)
        {
            OpenURL("https://github.com/SUDALV92/OctopathTraveler-TreasureChests-");
        }

        private void LabelBase3_MouseDown(object sender, MouseButtonEventArgs e)
        {
            OpenURL("https://github.com/turtle-insect/OctopathTraveler");
        }

        private void LabelDataSource1_MouseDown(object sender, MouseButtonEventArgs e)
        {
            OpenURL("https://docs.google.com/spreadsheets/d/14Kz5mTAYdxqdgjbkbotAMGC2aoiJBbrBUiLeh8Pwu0Q");
        }

        private void LabelDataSource2_MouseDown(object sender, MouseButtonEventArgs e)
        {
            OpenURL("https://docs.google.com/spreadsheets/d/1WGN0166crI5IbnJ4QADnLiNHrL2FUr0MVFqmWH7dBRg");
        }

        private void LabelDataSource3_MouseDown(object sender, MouseButtonEventArgs e)
        {
            OpenURL("https://docs.google.com/spreadsheets/d/1O1OYHmLNsUcak5dByXbmEFDaxIbp-mDSHGC6j92P5ho");
        }

        private static void OpenURL(string url)
        {
            System.Diagnostics.Process.Start("explorer.exe", url);
        }

        public static void ReportIssue()
        {
            OpenURL("https://github.com/Teriforge/OctopathTraveler-Tracker/issues");
        }

        private void ButtonReportIssues_Click(object sender, RoutedEventArgs e)
        {
            ReportIssue();
        }
    }
}
