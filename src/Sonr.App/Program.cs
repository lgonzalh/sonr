namespace Sonr.App;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        var paths = new Sonr.Core.AppPaths();
        if (PortableResources.NeedsExtraction(paths))
        {
            using var preparation = new PreparationForm(paths);
            if (preparation.ShowDialog() != DialogResult.OK) return;
        }
        Application.Run(new MainForm());
    }    
}
