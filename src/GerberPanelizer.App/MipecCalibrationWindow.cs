using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GerberPanelizer.Core.Formatting;
using GerberPanelizer.Core.Machines.Mipec;

namespace GerberPanelizer.App;

internal sealed class MipecCalibrationWindow : Window
{
    private readonly TextBox[,] fields = new TextBox[MipecToolLibrary.SlotCount, 4];
    private bool saving;

    public MipecCalibrationWindow(Window owner, MipecMagazineCalibration calibration, string path)
    {
        Owner = owner;
        Title = L("MipecLiveCalibration");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 690;
        Height = 590;
        MinWidth = 570;
        MinHeight = 350;
        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;
        var instruction = new TextBlock { Text = L("MipecLiveCalibrationHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(instruction, Dock.Top);
        root.Children.Add(instruction);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = L("Cancel"), IsCancel = true, ToolTip = L("MachineHintCancel"), Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = L("Save"), IsDefault = true, ToolTip = L("MipecLiveCalibrationSaveHint") };
        var defaults = new Button { Content = L("MipecCalibrationDefaults"), ToolTip = L("MipecCalibrationDefaultsHint"), Margin = new Thickness(0, 0, 12, 0) };
        defaults.Click += (_, _) => Fill(MipecMagazineCalibration.CreateDefault());
        actions.Children.Add(defaults);
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        Closing += (_, args) => args.Cancel = saving;
        save.Click += async (_, _) =>
        {
            string? error = null;
            try
            {
                var draft = ReadSlots();
                saving = true;
                IsEnabled = false;
                await draft.SaveAsync(path);
                saving = false;
                DialogResult = true;
            }
            catch (FormatException exception)
            {
                error = exception.Message;
            }
            catch (InvalidDataException)
            {
                error = L("MipecLiveCalibrationDuplicate");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warning("MIPEC rack calibration could not be saved.", exception);
                error = L("MipecLiveCalibrationFileError");
            }
            finally
            {
                saving = false;
                if (IsLoaded) IsEnabled = true;
            }
            if (error is not null) ShowError(error);
        };

        var grid = new Grid();
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = grid });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var index = 0; index < 4; index++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        var headings = new[] { L("MipecToolSlotLabel"), "X (mm)", "Y (mm)", L("MipecLivePickupZ"), L("MipecLiveDropZ") };
        var hints = new[] { "MipecLiveCalibrationX", "MipecLiveCalibrationY", "MipecLiveCalibrationPickup", "MipecLiveCalibrationDrop" };
        for (var row = 0; row <= MipecToolLibrary.SlotCount; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (row == 0)
            {
                for (var column = 0; column < headings.Length; column++)
                    Place(new TextBlock { Text = headings[column], Margin = new Thickness(5), FontWeight = FontWeights.SemiBold }, row, column);
                continue;
            }

            var slot = calibration.Slots.FirstOrDefault(entry => entry.Number == row);
            double?[] coordinates = [slot?.X, slot?.Y, slot?.PickupZ, slot?.DropZ];
            Place(new TextBlock { Text = row.ToString(CultureInfo.CurrentCulture), Margin = new Thickness(5), VerticalAlignment = VerticalAlignment.Center }, row, 0);
            for (var column = 0; column < coordinates.Length; column++)
            {
                var field = new TextBox
                {
                    Text = coordinates[column]?.ToString("G", CultureInfo.CurrentCulture) ?? "",
                    MaxLength = 32,
                    Margin = new Thickness(4),
                    ToolTip = L(hints[column]),
                };
                System.Windows.Automation.AutomationProperties.SetName(field, $"{row}: {headings[column + 1]}");
                fields[row - 1, column] = field;
                Place(field, row, column + 1);
            }
        }

        void Place(UIElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
    }

    private void Fill(MipecMagazineCalibration calibration)
    {
        for (var index = 0; index < fields.GetLength(0); index++)
        {
            var slot = calibration.Slots.Single(entry => entry.Number == index + 1);
            double[] values = [slot.X, slot.Y, slot.PickupZ, slot.DropZ];
            for (var column = 0; column < values.Length; column++)
                fields[index, column].Text = values[column].ToString("G", CultureInfo.CurrentCulture);
        }
    }

    private MipecMagazineCalibration ReadSlots()
    {
        var slots = new List<MipecCalibratedSlot>();
        for (var index = 0; index < fields.GetLength(0); index++)
        {
            var text = Enumerable.Range(0, 4).Select(column => fields[index, column].Text).ToArray();
            if (text.All(string.IsNullOrWhiteSpace)) continue;
            var values = new double[text.Length];
            for (var column = 0; column < values.Length; column++)
            {
                if (FlexibleDoubleParser.TryParse(text[column], out values[column]) && double.IsFinite(values[column])) continue;
                fields[index, column].Focus();
                throw new FormatException(string.Format(CultureInfo.CurrentCulture, L("MipecLiveCalibrationInvalid"), index + 1));
            }
            slots.Add(new(index + 1, values[0], values[1], values[2], values[3]));
        }
        return new(slots);
    }

    private void ShowError(string message) => MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    private static string L(string key) => LocalizationService.Instance[key];
}
