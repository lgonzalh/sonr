using Sonr.Core;

namespace Sonr.App;

/// <summary>Preparación clásica de una sola vez cuando sonr.exe se copia sin las carpetas de trabajo.</summary>
internal sealed class PreparationForm : Form
{
    private readonly AppPaths _paths;
    private readonly ProgressBar _bar;
    private readonly Label _status;
    public bool Succeeded { get; private set; }

    public PreparationForm(AppPaths paths)
    {
        _paths = paths;
        Text = "Preparando Sonr";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(470, 126);
        BackColor = SystemColors.Control;
        Font = new Font("Segoe UI", 9F);
        _status = new Label
        {
            Text = "Preparando los componentes locales para esta copia…",
            AutoSize = false,
            Location = new Point(18, 18),
            Size = new Size(430, 38)
        };
        _bar = new ProgressBar { Location = new Point(18, 68), Size = new Size(432, 23), Minimum = 0, Maximum = 100 };
        Controls.Add(_status);
        Controls.Add(_bar);
        Shown += async (_, _) => await PrepareAsync();
    }

    private async Task PrepareAsync()
    {
        try
        {
            var progress = new Progress<int>(value => _bar.Value = Math.Clamp(value, 0, 100));
            await Task.Run(() => PortableResources.Extract(_paths, progress));
            Succeeded = true;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudieron preparar los componentes locales.";
            MessageBox.Show(this, ex.Message, "Sonr", MessageBoxButtons.OK, MessageBoxIcon.Error);
            DialogResult = DialogResult.Cancel;
        }
    }
}
