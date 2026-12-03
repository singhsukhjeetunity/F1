// Simulation-only desktop operator dashboard. No live broker orders.
using System;
using System.IO;
using System.Windows;
using PropRotation.Core;

namespace PropRotation.Dashboard
{
    public static class MainApp
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                string directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PropRotation");
                Directory.CreateDirectory(directory);
                using (var engine = new RotationEngine(
                    new AtomicXmlStore(Path.Combine(directory, "operator-state.xml"))))
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.Run(new DashboardWindow(engine));
                }
                return 0;
            }
            catch (Exception error)
            {
                MessageBox.Show(error.ToString(), "Prop Rotation: fail-closed startup",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
