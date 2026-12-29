using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;
using GerberPanelizer.Core.Parsing;

namespace GerberPanelizer.App;

public sealed class PanelPreviewControl : FrameworkElement
{
    public static readonly DependencyProperty PlacementsProperty = DependencyProperty.Register(nameof(Placements), typeof(IEnumerable<BoardPlacement>), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPlacementsChanged));
    public static readonly DependencyProperty LayersProperty = DependencyProperty.Register(nameof(Layers), typeof(IEnumerable<LayerItemViewModel>), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(null, OnLayersChanged));
    public static readonly DependencyProperty PanelWidthMmProperty = RegisterStaticVisualProperty(nameof(PanelWidthMm), 200d);
    public static readonly DependencyProperty PanelHeightMmProperty = RegisterStaticVisualProperty(nameof(PanelHeightMm), 130d);
    public static readonly DependencyProperty PanelPinsProperty = DependencyProperty.Register(nameof(PanelPins),
        typeof(IReadOnlyList<PanelPin>), typeof(PanelPreviewControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticVisualPropertyChanged));
    public static readonly DependencyProperty PanelMagazineProperty = DependencyProperty.Register(nameof(PanelMagazine),
        typeof(MipecPanelMagazine), typeof(PanelPreviewControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticVisualPropertyChanged));
    public static readonly DependencyProperty WorkspaceWidthMmProperty = RegisterStaticVisualProperty(nameof(WorkspaceWidthMm), 200d);
    public static readonly DependencyProperty WorkspaceHeightMmProperty = RegisterStaticVisualProperty(nameof(WorkspaceHeightMm), 130d);
    public static readonly DependencyProperty StagingAreaLabelProperty = RegisterStaticVisualProperty(nameof(StagingAreaLabel), string.Empty);
    public static readonly DependencyProperty MachinePositionXMillimetresProperty = DependencyProperty.Register(nameof(MachinePositionXMillimetres), typeof(double), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MachinePositionYMillimetresProperty = DependencyProperty.Register(nameof(MachinePositionYMillimetres), typeof(double), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShowMachinePositionProperty = DependencyProperty.Register(nameof(ShowMachinePosition), typeof(bool), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MachinePositionLabelProperty = DependencyProperty.Register(nameof(MachinePositionLabel), typeof(string), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MachinePositionColorProperty = DependencyProperty.Register(nameof(MachinePositionColor), typeof(string), typeof(PanelPreviewControl), new FrameworkPropertyMetadata("#B42318", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MachinePathProperty = DependencyProperty.Register(nameof(MachinePath), typeof(IEnumerable<PcbPoint>), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnMachinePathChanged));
    public static readonly DependencyProperty MovePlacementCommandProperty = DependencyProperty.Register(nameof(MovePlacementCommand), typeof(ICommand), typeof(PanelPreviewControl));
    public static readonly DependencyProperty DeletePlacementCommandProperty = DependencyProperty.Register(nameof(DeletePlacementCommand), typeof(ICommand), typeof(PanelPreviewControl));
    public static readonly DependencyProperty CanModifyPlacementsProperty = DependencyProperty.Register(nameof(CanModifyPlacements), typeof(bool), typeof(PanelPreviewControl), new PropertyMetadata(true, OnCanModifyPlacementsChanged));
    public static readonly DependencyProperty SelectedPlacementProperty = DependencyProperty.Register(nameof(SelectedPlacement), typeof(BoardPlacement), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticVisualPropertyChanged));
    public static readonly DependencyProperty BoardContextNameLabelProperty = DependencyProperty.Register(nameof(BoardContextNameLabel), typeof(string), typeof(PanelPreviewControl), new PropertyMetadata("Board"));
    public static readonly DependencyProperty BoardContextLayersLabelProperty = DependencyProperty.Register(nameof(BoardContextLayersLabel), typeof(string), typeof(PanelPreviewControl), new PropertyMetadata("Layers"));

    private readonly Dictionary<BoardPlacement, PcbPoint> transientOffsets = new();
    private readonly Dictionary<BoardPlacement, PcbPoint> dragOriginOffsets = new();
    private readonly HashSet<string> selectedPlacementIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> selectionBaseIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ManufacturingFile, Drawing> fileDrawings = new(ReferenceEqualityComparer.Instance);
    private INotifyCollectionChanged? observableLayers;
    private INotifyCollectionChanged? observableMachinePath;
    private Drawing? staticDrawing;
    private StreamGeometry? machinePathGeometry;
    private bool staticDrawingDirty = true;
    private bool machinePathDirty = true;
    private double zoom = 1;
    private Vector pan;
    private bool isPanning;
    private bool isDraggingPlacement;
    private bool isSelectingPlacements;
    private Point pointerOrigin;
    private PcbPoint selectionOrigin;
    private PcbPoint selectionCurrent;
    private BoardPlacement? draggedPlacement;

    public PanelPreviewControl()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public IEnumerable<BoardPlacement>? Placements { get => (IEnumerable<BoardPlacement>?)GetValue(PlacementsProperty); set => SetValue(PlacementsProperty, value); }
    public IEnumerable<LayerItemViewModel>? Layers { get => (IEnumerable<LayerItemViewModel>?)GetValue(LayersProperty); set => SetValue(LayersProperty, value); }
    public double PanelWidthMm { get => (double)GetValue(PanelWidthMmProperty); set => SetValue(PanelWidthMmProperty, value); }
    public double PanelHeightMm { get => (double)GetValue(PanelHeightMmProperty); set => SetValue(PanelHeightMmProperty, value); }
    public IReadOnlyList<PanelPin>? PanelPins { get => (IReadOnlyList<PanelPin>?)GetValue(PanelPinsProperty); set => SetValue(PanelPinsProperty, value); }
    public MipecPanelMagazine? PanelMagazine { get => (MipecPanelMagazine?)GetValue(PanelMagazineProperty); set => SetValue(PanelMagazineProperty, value); }
    public double WorkspaceWidthMm { get => (double)GetValue(WorkspaceWidthMmProperty); set => SetValue(WorkspaceWidthMmProperty, value); }
    public double WorkspaceHeightMm { get => (double)GetValue(WorkspaceHeightMmProperty); set => SetValue(WorkspaceHeightMmProperty, value); }
    public string StagingAreaLabel { get => (string)GetValue(StagingAreaLabelProperty); set => SetValue(StagingAreaLabelProperty, value); }
    public double MachinePositionXMillimetres { get => (double)GetValue(MachinePositionXMillimetresProperty); set => SetValue(MachinePositionXMillimetresProperty, value); }
    public double MachinePositionYMillimetres { get => (double)GetValue(MachinePositionYMillimetresProperty); set => SetValue(MachinePositionYMillimetresProperty, value); }
    public bool ShowMachinePosition { get => (bool)GetValue(ShowMachinePositionProperty); set => SetValue(ShowMachinePositionProperty, value); }
    public string MachinePositionLabel { get => (string)GetValue(MachinePositionLabelProperty); set => SetValue(MachinePositionLabelProperty, value); }
    public string MachinePositionColor { get => (string)GetValue(MachinePositionColorProperty); set => SetValue(MachinePositionColorProperty, value); }
    public IEnumerable<PcbPoint>? MachinePath { get => (IEnumerable<PcbPoint>?)GetValue(MachinePathProperty); set => SetValue(MachinePathProperty, value); }
    public ICommand? MovePlacementCommand { get => (ICommand?)GetValue(MovePlacementCommandProperty); set => SetValue(MovePlacementCommandProperty, value); }
    public ICommand? DeletePlacementCommand { get => (ICommand?)GetValue(DeletePlacementCommandProperty); set => SetValue(DeletePlacementCommandProperty, value); }
    public bool CanModifyPlacements { get => (bool)GetValue(CanModifyPlacementsProperty); set => SetValue(CanModifyPlacementsProperty, value); }
    public BoardPlacement? SelectedPlacement { get => (BoardPlacement?)GetValue(SelectedPlacementProperty); set => SetValue(SelectedPlacementProperty, value); }
    public string BoardContextNameLabel { get => (string)GetValue(BoardContextNameLabelProperty); set => SetValue(BoardContextNameLabelProperty, value); }
    public string BoardContextLayersLabel { get => (string)GetValue(BoardContextLayersLabelProperty); set => SetValue(BoardContextLayersLabelProperty, value); }

    private static DependencyProperty RegisterStaticVisualProperty<T>(string name, T defaultValue) => DependencyProperty.Register(name, typeof(T), typeof(PanelPreviewControl), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticVisualPropertyChanged));

    private static void OnStaticVisualPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        var control = (PanelPreviewControl)dependencyObject;
        control.staticDrawingDirty = true;
        control.machinePathDirty = true;
        control.InvalidateVisual();
    }

    /// <summary>Deletes the selected placement through <see cref="DeletePlacementCommand"/>.</summary>
    public void RequestDeleteSelection()
    {
        var placements = GetSelectedPlacements();
        if (placements.Count == 0 && SelectedPlacement is { } placement) placements = [placement];
        if (placements.Count == 0) return;
        var request = new PlacementSelectionRequest(placements);
        if (DeletePlacementCommand?.CanExecute(request) == true) DeletePlacementCommand.Execute(request);
    }

    private static void OnPlacementsChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        var control = (PanelPreviewControl)dependencyObject;
        control.transientOffsets.Clear();
        var placements = (eventArgs.NewValue as IEnumerable<BoardPlacement> ?? Enumerable.Empty<BoardPlacement>()).ToList();
        control.selectedPlacementIds.IntersectWith(placements.Select(placement => placement.Board.Id));
        if (control.SelectedPlacement is { } selected)
        {
            control.SelectedPlacement = placements.FirstOrDefault(placement => string.Equals(placement.Board.Id, selected.Board.Id, StringComparison.OrdinalIgnoreCase));
        }
        if (control.SelectedPlacement is null && control.selectedPlacementIds.Count > 0)
        {
            control.SelectedPlacement = placements.LastOrDefault(placement => control.selectedPlacementIds.Contains(placement.Board.Id));
        }
        control.staticDrawingDirty = true;
        control.InvalidateVisual();
    }

    private static void OnLayersChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        var control = (PanelPreviewControl)dependencyObject;
        control.DetachLayerEvents(eventArgs.OldValue as IEnumerable<LayerItemViewModel>);
        control.AttachLayerEvents(eventArgs.NewValue as IEnumerable<LayerItemViewModel>);
        control.fileDrawings.Clear();
        control.staticDrawingDirty = true;
        control.InvalidateVisual();
    }

    private static void OnMachinePathChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        var control = (PanelPreviewControl)dependencyObject;
        if (control.observableMachinePath is not null) control.observableMachinePath.CollectionChanged -= control.OnMachinePathChanged;
        control.observableMachinePath = eventArgs.NewValue as INotifyCollectionChanged;
        if (control.observableMachinePath is not null) control.observableMachinePath.CollectionChanged += control.OnMachinePathChanged;
        control.machinePathDirty = true;
        control.InvalidateVisual();
    }

    private static void OnCanModifyPlacementsChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.NewValue is true) return;
        ((PanelPreviewControl)dependencyObject).CancelPlacementDrag();
    }

    private void OnMachinePathChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        machinePathDirty = true;
        InvalidateVisual();
    }

    private void AttachLayerEvents(IEnumerable<LayerItemViewModel>? layers)
    {
        if (layers is INotifyCollectionChanged changed)
        {
            observableLayers = changed;
            changed.CollectionChanged += OnLayerCollectionChanged;
        }
        foreach (var layer in layers ?? Enumerable.Empty<LayerItemViewModel>()) layer.PropertyChanged += OnLayerPropertyChanged;
    }

    private void DetachLayerEvents(IEnumerable<LayerItemViewModel>? layers)
    {
        if (observableLayers is not null) observableLayers.CollectionChanged -= OnLayerCollectionChanged;
        observableLayers = null;
        foreach (var layer in layers ?? Enumerable.Empty<LayerItemViewModel>()) layer.PropertyChanged -= OnLayerPropertyChanged;
    }

    private void OnLayerCollectionChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (eventArgs.OldItems is IEnumerable oldItems) foreach (var layer in oldItems.OfType<LayerItemViewModel>()) layer.PropertyChanged -= OnLayerPropertyChanged;
        if (eventArgs.NewItems is IEnumerable newItems) foreach (var layer in newItems.OfType<LayerItemViewModel>()) layer.PropertyChanged += OnLayerPropertyChanged;
        fileDrawings.Clear();
        staticDrawingDirty = true;
        InvalidateVisual();
    }

    private void OnLayerPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        fileDrawings.Clear();
        staticDrawingDirty = true;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        staticDrawingDirty = true;
        machinePathDirty = true;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (ActualWidth <= 0 || ActualHeight <= 0 || PanelWidthMm <= 0 || PanelHeightMm <= 0 || WorkspaceWidthMm <= 0 || WorkspaceHeightMm <= 0) return;
        // An explicit transparent surface makes wheel/pan input available over every point of the work area,
        // including empty grid cells where no Gerber geometry is drawn.
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        drawingContext.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        if (staticDrawingDirty || staticDrawing is null) RebuildStaticDrawing();
        drawingContext.DrawDrawing(staticDrawing);
        if (isSelectingPlacements) DrawSelectionRectangle(drawingContext);
        DrawMachinePath(drawingContext);
        if (ShowMachinePosition) DrawMachinePosition(drawingContext);
        drawingContext.Pop();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs eventArgs)
    {
        base.OnMouseWheel(eventArgs);
        if (PanelWidthMm <= 0 || PanelHeightMm <= 0) return;
        var pointer = eventArgs.GetPosition(this);
        var pointBefore = ScreenToPanel(pointer);
        zoom = Math.Clamp(zoom * (eventArgs.Delta > 0 ? 1.18 : 1 / 1.18), 0.35, 12);
        var unzoomed = PanelToUnzoomedScreen(pointBefore);
        var center = GetViewportCenter();
        pan = pointer - center - (unzoomed - center) * zoom;
        Cursor = zoom > 1.001 ? Cursors.SizeAll : Cursors.Arrow;
        staticDrawingDirty = true;
        machinePathDirty = true;
        InvalidateVisual();
        eventArgs.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs eventArgs)
    {
        base.OnMouseDown(eventArgs);
        Focus();
        var pointer = eventArgs.GetPosition(this);
        pointerOrigin = pointer;
        if (eventArgs.ChangedButton == MouseButton.Middle || (eventArgs.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        {
            isPanning = true;
            Cursor = Cursors.SizeAll;
            CaptureMouse();
            eventArgs.Handled = true;
            return;
        }

        if (eventArgs.ChangedButton == MouseButton.Right)
        {
            var contextPlacement = HitTestPlacement(ScreenToPanel(pointer));
            SetSelection(contextPlacement is null ? [] : [contextPlacement], contextPlacement);
            if (contextPlacement is not null) OpenBoardContextMenu(contextPlacement);
            eventArgs.Handled = contextPlacement is not null;
            return;
        }

        if (eventArgs.ChangedButton != MouseButton.Left) return;
        var panelPointer = ScreenToPanel(pointer);
        var hit = HitTestPlacement(panelPointer);
        if (hit is { } placement)
        {
            var additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (additive)
            {
                if (selectedPlacementIds.Contains(placement.Board.Id)) selectedPlacementIds.Remove(placement.Board.Id); else selectedPlacementIds.Add(placement.Board.Id);
                SelectedPlacement = selectedPlacementIds.Contains(placement.Board.Id) ? placement : GetSelectedPlacements().LastOrDefault();
                staticDrawingDirty = true;
            }
            else if (!selectedPlacementIds.Contains(placement.Board.Id))
            {
                SetSelection([placement], placement);
            }
            if (!selectedPlacementIds.Contains(placement.Board.Id))
            {
                InvalidateVisual();
                eventArgs.Handled = true;
                return;
            }
            if (!CanModifyPlacements)
            {
                InvalidateVisual();
                eventArgs.Handled = true;
                return;
            }
            draggedPlacement = placement;
            dragOriginOffsets.Clear();
            foreach (var selected in GetSelectedPlacements()) dragOriginOffsets[selected] = GetEffectivePlacement(selected).Offset;
            isDraggingPlacement = true;
            Cursor = Cursors.SizeAll;
            CaptureMouse();
        }
        else
        {
            selectionOrigin = panelPointer;
            selectionCurrent = panelPointer;
            selectionBaseIds.Clear();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) selectionBaseIds.UnionWith(selectedPlacementIds);
            else SetSelection([], null);
            isSelectingPlacements = true;
            Cursor = Cursors.Cross;
            CaptureMouse();
        }
        InvalidateVisual();
        eventArgs.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs eventArgs)
    {
        base.OnMouseMove(eventArgs);
        var pointer = eventArgs.GetPosition(this);
        if (isPanning)
        {
            pan += pointer - pointerOrigin;
            pointerOrigin = pointer;
            staticDrawingDirty = true;
            machinePathDirty = true;
            InvalidateVisual();
            eventArgs.Handled = true;
            return;
        }

        if (isSelectingPlacements)
        {
            selectionCurrent = ScreenToPanel(pointer);
            UpdateRectangleSelection();
            InvalidateVisual();
            eventArgs.Handled = true;
            return;
        }

        if (!isDraggingPlacement || draggedPlacement is null) return;
        if (!CanModifyPlacements)
        {
            CancelPlacementDrag();
            eventArgs.Handled = true;
            return;
        }
        var from = ScreenToPanel(pointerOrigin);
        var to = ScreenToPanel(pointer);
        var requestedDelta = new PcbPoint(to.X - from.X, to.Y - from.Y);
        var originPlacements = dragOriginOffsets.Select(pair => pair.Key with { Offset = pair.Value }).ToList();
        var delta = PanelSelection.ClampGroupDelta(originPlacements, requestedDelta, new PcbSize(WorkspaceWidthMm, WorkspaceHeightMm));
        foreach (var pair in dragOriginOffsets) transientOffsets[pair.Key] = pair.Value.Translate(delta.X, delta.Y);
        staticDrawingDirty = true;
        InvalidateVisual();
        eventArgs.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs eventArgs)
    {
        base.OnMouseUp(eventArgs);
        if (isPanning)
        {
            EndPointerOperation();
            eventArgs.Handled = true;
            return;
        }

        if (isSelectingPlacements && eventArgs.ChangedButton == MouseButton.Left)
        {
            selectionCurrent = ScreenToPanel(eventArgs.GetPosition(this));
            UpdateRectangleSelection();
            EndPointerOperation();
            InvalidateVisual();
            eventArgs.Handled = true;
            return;
        }

        if (isDraggingPlacement && eventArgs.ChangedButton == MouseButton.Left)
        {
            var moves = dragOriginOffsets.Select(pair => new PlacementMoveRequest(pair.Key, transientOffsets.TryGetValue(pair.Key, out var offset) ? offset : pair.Value))
                .Where(move => !move.RequestedOffset.Equals(move.Placement.Offset)).ToList();
            EndPointerOperation();
            if (CanModifyPlacements && moves.Count > 0)
            {
                var request = new PlacementBatchMoveRequest(moves);
                if (MovePlacementCommand?.CanExecute(request) == true) MovePlacementCommand.Execute(request);
            }
            InvalidateVisual();
            eventArgs.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs eventArgs)
    {
        base.OnLostMouseCapture(eventArgs);
        foreach (var placement in dragOriginOffsets.Keys) transientOffsets.Remove(placement);
        isPanning = false;
        isDraggingPlacement = false;
        isSelectingPlacements = false;
        draggedPlacement = null;
        dragOriginOffsets.Clear();
        staticDrawingDirty = true;
        InvalidateVisual();
        Cursor = zoom > 1.001 ? Cursors.SizeAll : Cursors.Arrow;
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        base.OnKeyDown(eventArgs);
        if (eventArgs.Key == Key.Delete)
        {
            RequestDeleteSelection();
            eventArgs.Handled = true;
        }
        else if (eventArgs.Key == Key.Home)
        {
            zoom = 1;
            pan = default;
            Cursor = Cursors.Arrow;
            staticDrawingDirty = true;
            machinePathDirty = true;
            InvalidateVisual();
            eventArgs.Handled = true;
        }
    }

    private void EndPointerOperation()
    {
        foreach (var placement in dragOriginOffsets.Keys) transientOffsets.Remove(placement);
        isPanning = false;
        isDraggingPlacement = false;
        isSelectingPlacements = false;
        draggedPlacement = null;
        dragOriginOffsets.Clear();
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = zoom > 1.001 ? Cursors.SizeAll : Cursors.Arrow;
    }

    private void CancelPlacementDrag()
    {
        if (!isDraggingPlacement) return;
        EndPointerOperation();
        staticDrawingDirty = true;
        InvalidateVisual();
    }

    private BoardPlacement? HitTestPlacement(PcbPoint point)
    {
        foreach (var placement in (Placements ?? Enumerable.Empty<BoardPlacement>()).Reverse())
        {
            var bounds = GetEffectivePlacement(placement).Bounds;
            if (point.X >= bounds.MinX && point.X <= bounds.MaxX && point.Y >= bounds.MinY && point.Y <= bounds.MaxY) return placement;
        }
        return null;
    }

    private BoardPlacement GetEffectivePlacement(BoardPlacement placement) => transientOffsets.TryGetValue(placement, out var offset) ? placement with { Offset = offset } : placement;

    private IReadOnlyList<BoardPlacement> GetSelectedPlacements() => (Placements ?? Enumerable.Empty<BoardPlacement>()).Where(placement => selectedPlacementIds.Contains(placement.Board.Id)).ToList();

    private void SetSelection(IEnumerable<BoardPlacement> placements, BoardPlacement? primary)
    {
        selectedPlacementIds.Clear();
        selectedPlacementIds.UnionWith(placements.Select(placement => placement.Board.Id));
        SelectedPlacement = primary;
        staticDrawingDirty = true;
        InvalidateVisual();
    }

    private void UpdateRectangleSelection()
    {
        var bounds = GetSelectionBounds();
        selectedPlacementIds.Clear();
        selectedPlacementIds.UnionWith(selectionBaseIds);
        foreach (var placement in Placements ?? Enumerable.Empty<BoardPlacement>())
        {
            if (PanelSelection.Intersects(GetEffectivePlacement(placement).Bounds, bounds)) selectedPlacementIds.Add(placement.Board.Id);
        }
        SelectedPlacement = GetSelectedPlacements().LastOrDefault();
        staticDrawingDirty = true;
    }

    private PcbBounds GetSelectionBounds() => new(
        Math.Min(selectionOrigin.X, selectionCurrent.X),
        Math.Min(selectionOrigin.Y, selectionCurrent.Y),
        Math.Max(selectionOrigin.X, selectionCurrent.X),
        Math.Max(selectionOrigin.Y, selectionCurrent.Y));

    private void RebuildStaticDrawing()
    {
        var group = new DrawingGroup();
        using (var context = group.Open())
        {
            DrawStagingArea(context);
            DrawPanelSubstrate(context);
            foreach (var placement in Placements ?? Enumerable.Empty<BoardPlacement>()) DrawBoard(context, GetEffectivePlacement(placement));
            foreach (var selected in GetSelectedPlacements()) DrawSelection(context, GetEffectivePlacement(selected).Bounds);
            DrawPanelPins(context);
            DrawPanelMagazine(context);
        }
        if (group.CanFreeze) group.Freeze();
        staticDrawing = group;
        staticDrawingDirty = false;
    }

    private void DrawPanelMagazine(DrawingContext context)
    {
        if (PanelMagazine is not { } magazine) return;
        var fill = new SolidColorBrush(Color.FromRgb(219, 234, 254));
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(30, 64, 175)), 1.5);
        var radius = Math.Min(12, Math.Min(magazine.WorkArea.Width / 28, 4) * PixelsPerMillimetre);
        for (var slot = 1; slot <= MipecToolLibrary.SlotCount; slot++)
        {
            var center = ToScreen(magazine.SlotCenter(slot));
            context.DrawEllipse(fill, outline, center, radius, radius);
            if (radius < 5) continue;
            var text = new FormattedText(slot.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), Math.Min(11, radius + 1), outline.Brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        }
    }

    private void DrawPanelPins(DrawingContext context)
    {
        if (PanelPins is not { Count: > 0 } pins) return;
        var pinFill = new SolidColorBrush(Color.FromArgb(120, 239, 68, 68));
        var pinOutline = new Pen(new SolidColorBrush(Color.FromRgb(153, 27, 27)), 2);
        var clearanceFill = new SolidColorBrush(Color.FromArgb(52, 239, 68, 68));
        var clearanceOutline = new Pen(pinOutline.Brush, 1) { DashStyle = DashStyles.Dash };
        foreach (var pin in pins)
        {
            var center = ToScreen(pin.Center);
            if (pin.ClearanceRadius > pin.Radius)
            {
                var clearance = pin.ClearanceRadius * PixelsPerMillimetre;
                context.DrawEllipse(clearanceFill, clearanceOutline, center, clearance, clearance);
            }
            var edge = ToScreen(pin.Center.Translate(pin.Radius, 0));
            var radius = Math.Abs(edge.X - center.X);
            context.DrawEllipse(pinFill, pinOutline, center, radius, radius);
            context.DrawLine(pinOutline, new Point(center.X - radius, center.Y), new Point(center.X + radius, center.Y));
            context.DrawLine(pinOutline, new Point(center.X, center.Y - radius), new Point(center.X, center.Y + radius));
        }
    }

    private void OpenBoardContextMenu(BoardPlacement placement)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = $"{BoardContextNameLabel}: {placement.Board.DisplayName}", FontWeight = FontWeights.SemiBold, IsEnabled = false });
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = $"{BoardContextLayersLabel}:", FontWeight = FontWeights.SemiBold, IsEnabled = false });
        foreach (var file in placement.Board.Files.OrderBy(file => file.Layer).ThenBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            menu.Items.Add(new System.Windows.Controls.MenuItem { Header = $"{GetLayerDisplayName(file.Layer)} — {file.Name}", IsEnabled = false });
        }
        ContextMenu = menu;
        menu.IsOpen = true;
    }

    private string GetLayerDisplayName(ManufacturingLayerKind kind)
    {
        var identifier = kind switch
        {
            ManufacturingLayerKind.Drill => "Drill",
            ManufacturingLayerKind.CopperTop => "Top",
            ManufacturingLayerKind.CopperBottom => "Bottom",
            ManufacturingLayerKind.Profile => "Outline",
            ManufacturingLayerKind.SilkScreenTop or ManufacturingLayerKind.SilkScreenBottom => "Silkscreen",
            _ => string.Empty,
        };
        return Layers?.FirstOrDefault(layer => layer.Identifier == identifier)?.Name ?? kind.ToString();
    }

    private void DrawSelection(DrawingContext context, PcbBounds bounds)
    {
        var topLeft = ToScreen(new PcbPoint(bounds.MinX, bounds.MaxY));
        var bottomRight = ToScreen(new PcbPoint(bounds.MaxX, bounds.MinY));
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(52, 16, 185, 172)), new Pen(new SolidColorBrush(Color.FromRgb(0, 94, 86)), 3), new Rect(topLeft, bottomRight));
    }

    private void DrawSelectionRectangle(DrawingContext context)
    {
        var bounds = GetSelectionBounds();
        var topLeft = ToScreen(new PcbPoint(bounds.MinX, bounds.MaxY));
        var bottomRight = ToScreen(new PcbPoint(bounds.MaxX, bounds.MinY));
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(42, 37, 99, 235)), new Pen(new SolidColorBrush(Color.FromRgb(37, 99, 235)), 1.5) { DashStyle = DashStyles.Dash }, new Rect(topLeft, bottomRight));
    }

    private void DrawBoard(DrawingContext context, BoardPlacement placement)
    {
        foreach (var file in placement.Board.Files)
        {
            var layer = file.Format == FileFormat.Excellon ? ManufacturingLayerKind.Drill : file.Layer;
            if (!TryGetLayer(layer, out var brush)) continue;
            if (!fileDrawings.TryGetValue(file, out var drawing))
            {
                drawing = BuildFileDrawing(file, brush);
                fileDrawings[file] = drawing;
            }
            context.PushTransform(CreatePlacementTransform(placement));
            context.DrawDrawing(drawing);
            context.Pop();
        }
    }

    private bool TryGetLayer(ManufacturingLayerKind kind, out Brush brush)
    {
        var layerName = kind switch
        {
            ManufacturingLayerKind.Drill => "Drill",
            ManufacturingLayerKind.CopperTop => "Top",
            ManufacturingLayerKind.CopperBottom => "Bottom",
            ManufacturingLayerKind.Profile => "Outline",
            ManufacturingLayerKind.SilkScreenTop or ManufacturingLayerKind.SilkScreenBottom => "Silkscreen",
            _ => string.Empty,
        };
        var layer = Layers?.FirstOrDefault(candidate => candidate.Identifier == layerName && candidate.IsVisible);
        brush = layer?.Brush ?? Brushes.Transparent;
        return layer is not null;
    }

    private Drawing BuildFileDrawing(ManufacturingFile file, Brush brush)
    {
        var group = new DrawingGroup();
        using (var context = group.Open())
        {
            try
            {
                if (file.Format == FileFormat.Gerber) DrawGerberFile(context, file.Content, brush);
                else if (file.Format == FileFormat.Excellon) DrawExcellonFile(context, file.Content, brush);
            }
            catch (ArgumentException) { }
        }
        if (group.CanFreeze) group.Freeze();
        return group;
    }

    private static void DrawGerberFile(DrawingContext context, string content, Brush brush)
    {
        var document = new GerberParser().Parse(content);
        foreach (var operation in document.Operations)
        {
            if (operation.Type == GerberOperationType.Move) continue;
            var start = ToDrawingPoint(operation.Start);
            var end = ToDrawingPoint(operation.End);
            var diameter = Math.Max(.01, operation.ApertureDiameterMillimetres);
            if (operation.Type == GerberOperationType.Draw) context.DrawLine(CreateTracePen(brush, diameter), start, end);
            if (operation.Type == GerberOperationType.Flash) DrawGerberFlash(context, brush, end, operation.Aperture);
            if (operation.Type == GerberOperationType.Region) DrawGerberRegion(context, brush, operation.RegionPoints);
        }
    }

    private static void DrawGerberRegion(DrawingContext context, Brush brush, IReadOnlyList<PcbPoint>? points)
    {
        if (points is not { Count: >= 3 }) return;
        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            geometryContext.BeginFigure(ToDrawingPoint(points[0]), isFilled: true, isClosed: true);
            geometryContext.PolyLineTo(points.Skip(1).Select(ToDrawingPoint).ToArray(), isStroked: false, isSmoothJoin: false);
        }
        if (geometry.CanFreeze) geometry.Freeze();
        context.DrawGeometry(brush, null, geometry);
    }

    private static void DrawGerberFlash(DrawingContext context, Brush brush, Point center, GerberAperture aperture)
    {
        var width = Math.Max(.01, aperture.WidthMillimetres);
        var height = Math.Max(.01, aperture.HeightMillimetres);
        var bounds = new Rect(center.X - width / 2, center.Y - height / 2, width, height);
        switch (aperture.Shape)
        {
            case GerberApertureShape.Rectangle:
                context.DrawRectangle(brush, null, bounds);
                break;
            case GerberApertureShape.Obround:
                context.DrawRoundedRectangle(brush, null, bounds, Math.Min(width, height) / 2, Math.Min(width, height) / 2);
                break;
            case GerberApertureShape.Circle:
            case GerberApertureShape.Polygon:
                context.DrawEllipse(brush, null, center, width / 2, height / 2);
                break;
        }
    }

    private static Pen CreateTracePen(Brush brush, double thickness) => new(brush, thickness)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round,
    };

    private void DrawPanelSubstrate(DrawingContext context)
    {
        var panelBounds = new Rect(ToScreen(new PcbPoint(0, PanelHeightMm)), ToScreen(new PcbPoint(PanelWidthMm, 0)));
        context.DrawRectangle(Brushes.White, null, panelBounds);

        var gridSpacingMm = 5d;
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(233, 240, 239)), Math.Max(.35, PixelsPerMillimetre * .025));
        var majorGridPen = new Pen(new SolidColorBrush(Color.FromRgb(215, 228, 225)), Math.Max(.5, PixelsPerMillimetre * .04));
        for (var x = 0d; x <= PanelWidthMm + .001; x += gridSpacingMm)
        {
            context.DrawLine(IsMajorGridLine(x) ? majorGridPen : gridPen, ToScreen(new PcbPoint(x, 0)), ToScreen(new PcbPoint(x, PanelHeightMm)));
        }
        for (var y = 0d; y <= PanelHeightMm + .001; y += gridSpacingMm)
        {
            context.DrawLine(IsMajorGridLine(y) ? majorGridPen : gridPen, ToScreen(new PcbPoint(0, y)), ToScreen(new PcbPoint(PanelWidthMm, y)));
        }
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(11, 118, 110)), Math.Max(1, PixelsPerMillimetre * .08)), panelBounds);
    }

    private void DrawStagingArea(DrawingContext context)
    {
        if (WorkspaceWidthMm <= PanelWidthMm + .001) return;
        var stagingBounds = new Rect(ToScreen(new PcbPoint(PanelWidthMm, WorkspaceHeightMm)), ToScreen(new PcbPoint(WorkspaceWidthMm, 0)));
        var border = new Pen(new SolidColorBrush(Color.FromRgb(160, 181, 178)), Math.Max(.75, PixelsPerMillimetre * .04)) { DashStyle = DashStyles.Dash };
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(231, 238, 237)), border, stagingBounds);
        if (string.IsNullOrWhiteSpace(StagingAreaLabel)) return;
        var text = new FormattedText(StagingAreaLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, new SolidColorBrush(Color.FromRgb(72, 103, 99)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        context.DrawText(text, new Point(stagingBounds.Left + 8, stagingBounds.Top + 6));
    }

    private void DrawMachinePosition(DrawingContext context)
    {
        var point = ToScreen(new PcbPoint(MachinePositionXMillimetres, MachinePositionYMillimetres));
        var radius = Math.Max(7, PixelsPerMillimetre * 1.5);
        var accent = CreateMachinePositionBrush();
        var halo = new SolidColorBrush(Color.FromArgb(72, accent.Color.R, accent.Color.G, accent.Color.B));
        context.DrawEllipse(halo, null, point, radius * 1.8, radius * 1.8);
        context.DrawEllipse(Brushes.White, new Pen(accent, 2), point, radius, radius);
        context.DrawLine(new Pen(accent, 2), new Point(point.X - radius * 1.6, point.Y), new Point(point.X + radius * 1.6, point.Y));
        context.DrawLine(new Pen(accent, 2), new Point(point.X, point.Y - radius * 1.6), new Point(point.X, point.Y + radius * 1.6));
        if (string.IsNullOrWhiteSpace(MachinePositionLabel)) return;
        var text = new FormattedText(MachinePositionLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, accent, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var origin = new Point(Math.Clamp(point.X + radius + 5, 4, Math.Max(4, ActualWidth - text.Width - 4)), Math.Clamp(point.Y - radius - text.Height - 4, 4, Math.Max(4, ActualHeight - text.Height - 4)));
        context.DrawRoundedRectangle(Brushes.White, new Pen(accent, 1), new Rect(origin.X - 4, origin.Y - 2, text.Width + 8, text.Height + 4), 3, 3);
        context.DrawText(text, origin);
    }

    private void DrawMachinePath(DrawingContext context)
    {
        if (MachinePath is null) return;
        if (machinePathDirty || machinePathGeometry is null) RebuildMachinePathGeometry();
        if (machinePathGeometry is null) return;
        var accent = CreateMachinePositionBrush();
        var trace = new Pen(new SolidColorBrush(Color.FromArgb(185, accent.Color.R, accent.Color.G, accent.Color.B)), Math.Max(1.5, PixelsPerMillimetre * .24)) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        context.DrawGeometry(null, trace, machinePathGeometry);
    }

    private void RebuildMachinePathGeometry()
    {
        var points = MachinePath?.Select(ToScreen).ToList() ?? [];
        if (points.Count < 2)
        {
            machinePathGeometry = null;
            machinePathDirty = false;
            return;
        }
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points.Skip(1).ToList(), true, false);
        }
        if (geometry.CanFreeze) geometry.Freeze();
        machinePathGeometry = geometry;
        machinePathDirty = false;
    }

    private static bool IsMajorGridLine(double value) => Math.Abs(value % 25) < .001 || Math.Abs(value % 25 - 25) < .001;

    private SolidColorBrush CreateMachinePositionBrush()
    {
        try
        {
            if (ColorConverter.ConvertFromString(MachinePositionColor) is Color color) return new SolidColorBrush(color);
        }
        catch (FormatException) { }
        return new SolidColorBrush(Color.FromRgb(180, 35, 24));
    }

    private static void DrawExcellonFile(DrawingContext context, string content, Brush brush)
    {
        var document = new ExcellonParser().Parse(content);
        foreach (var hit in document.Hits)
        {
            var diameterMm = document.Tools.TryGetValue(hit.ToolNumber, out var diameter) ? diameter : 0.5;
            var radius = Math.Max(.01, diameterMm) / 2;
            context.DrawEllipse(brush, null, ToDrawingPoint(hit.Position), radius, radius);
        }
    }

    private Transform CreatePlacementTransform(BoardPlacement placement)
    {
        var origin = ToScreen(placement.TransformPoint(new PcbPoint(0, 0)));
        var xAxis = ToScreen(placement.TransformPoint(new PcbPoint(1, 0)));
        var yAxis = ToScreen(placement.TransformPoint(new PcbPoint(0, -1)));
        return new MatrixTransform(new Matrix(xAxis.X - origin.X, xAxis.Y - origin.Y, yAxis.X - origin.X, yAxis.Y - origin.Y, origin.X, origin.Y));
    }

    private static Point ToDrawingPoint(PcbPoint point) => new(point.X, -point.Y);

    private double MagazineDepth => PanelMagazine is null ? 0 : MipecPanelMagazine.PreviewDepth;
    private double ViewHeight => WorkspaceHeightMm + MagazineDepth;
    private double PixelsPerMillimetre => Math.Min(ActualWidth / WorkspaceWidthMm, ActualHeight / ViewHeight) * zoom;

    private Point ToScreen(PcbPoint point)
    {
        var unzoomed = PanelToUnzoomedScreen(point);
        var center = GetViewportCenter();
        return center + (unzoomed - center) * zoom + pan;
    }

    private Point PanelToUnzoomedScreen(PcbPoint point)
    {
        var scale = Math.Min(ActualWidth / WorkspaceWidthMm, ActualHeight / ViewHeight);
        var width = WorkspaceWidthMm * scale;
        var height = ViewHeight * scale;
        return new Point((ActualWidth - width) / 2 + point.X * scale, (ActualHeight - height) / 2 + (WorkspaceHeightMm - point.Y) * scale);
    }

    private PcbPoint ScreenToPanel(Point point)
    {
        var center = GetViewportCenter();
        var unzoomed = center + (point - center - pan) / zoom;
        var scale = Math.Min(ActualWidth / WorkspaceWidthMm, ActualHeight / ViewHeight);
        var width = WorkspaceWidthMm * scale;
        var height = ViewHeight * scale;
        return new PcbPoint((unzoomed.X - (ActualWidth - width) / 2) / scale, WorkspaceHeightMm - (unzoomed.Y - (ActualHeight - height) / 2) / scale);
    }

    private Point GetViewportCenter() => new(ActualWidth / 2, ActualHeight / 2);
}

/// <summary>Sent when a board is released after a manual drag.</summary>
public sealed record PlacementMoveRequest(BoardPlacement Placement, PcbPoint RequestedOffset);
public sealed record PlacementBatchMoveRequest(IReadOnlyList<PlacementMoveRequest> Moves);
public sealed record PlacementSelectionRequest(IReadOnlyList<BoardPlacement> Placements);
