using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GerberPanelizer.Core.Formatting;

namespace GerberPanelizer.App;

public partial class NumericInput : UserControl
{
    private static readonly Brush InvalidBorderBrush = new SolidColorBrush(Color.FromRgb(180, 35, 24));
    private Brush? normalBorderBrush;

    public NumericInput()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            normalBorderBrush ??= ValueTextBox.BorderBrush;
            UpdateText();
        };
    }

    public static readonly DependencyProperty DoubleValueProperty = DependencyProperty.Register(
        nameof(DoubleValue), typeof(double), typeof(NumericInput),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    public static readonly DependencyProperty IntValueProperty = DependencyProperty.Register(
        nameof(IntValue), typeof(int), typeof(NumericInput),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    public static readonly DependencyProperty IsIntegerProperty = DependencyProperty.Register(
        nameof(IsInteger), typeof(bool), typeof(NumericInput), new PropertyMetadata(false, OnValueChanged));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(NumericInput), new PropertyMetadata(0.1d));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(NumericInput), new PropertyMetadata(double.NegativeInfinity));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(NumericInput), new PropertyMetadata(double.PositiveInfinity));

    public double DoubleValue { get => (double)GetValue(DoubleValueProperty); set => SetValue(DoubleValueProperty, value); }
    public int IntValue { get => (int)GetValue(IntValueProperty); set => SetValue(IntValueProperty, value); }
    public bool IsInteger { get => (bool)GetValue(IsIntegerProperty); set => SetValue(IsIntegerProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    private static void OnValueChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _) =>
        ((NumericInput)dependencyObject).UpdateTextUnlessEditing();

    private void UpdateTextUnlessEditing()
    {
        if (!IsLoaded || ValueTextBox.IsKeyboardFocusWithin) return;
        UpdateText();
    }

    private void UpdateText()
    {
        ValueTextBox.Text = IsInteger
            ? IntValue.ToString(CultureInfo.CurrentCulture)
            : DoubleValue.ToString("G", CultureInfo.CurrentCulture);
        SetValidationState(true);
    }

    private bool CommitText()
    {
        if (IsInteger)
        {
            var normalized = ValueTextBox.Text.Trim();
            if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value))
            {
                SetValidationState(false);
                return false;
            }
            SetCurrentValue(IntValueProperty, (int)Math.Clamp(value, Math.Ceiling(Minimum), Math.Floor(Maximum)));
        }
        else
        {
            if (!FlexibleDoubleParser.TryParse(ValueTextBox.Text, out var value))
            {
                SetValidationState(false);
                return false;
            }
            SetCurrentValue(DoubleValueProperty, Math.Clamp(value, Minimum, Maximum));
        }
        SetValidationState(true);
        return true;
    }

    private void ChangeValue(double direction)
    {
        if (!CommitText()) return;
        if (IsInteger)
        {
            var step = Math.Max(1, (int)Math.Round(Math.Abs(Step), MidpointRounding.AwayFromZero));
            SetCurrentValue(IntValueProperty, (int)Math.Clamp((long)IntValue + (long)(direction * step), Math.Ceiling(Minimum), Math.Floor(Maximum)));
        }
        else
        {
            var next = Math.Round(DoubleValue + direction * Math.Abs(Step), 10, MidpointRounding.AwayFromZero);
            SetCurrentValue(DoubleValueProperty, Math.Clamp(next, Minimum, Maximum));
        }
        UpdateText();
    }

    private void SetValidationState(bool isValid)
    {
        normalBorderBrush ??= ValueTextBox.BorderBrush;
        ValueTextBox.BorderBrush = isValid ? normalBorderBrush : InvalidBorderBrush;
    }

    private void ValueTextBox_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitText();

    private void ValueTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (CommitText()) UpdateText();
        e.Handled = true;
    }

    private void DecreaseButton_OnClick(object sender, RoutedEventArgs e) => ChangeValue(-1);
    private void IncreaseButton_OnClick(object sender, RoutedEventArgs e) => ChangeValue(1);
}
