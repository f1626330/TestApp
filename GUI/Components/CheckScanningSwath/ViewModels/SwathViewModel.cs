using Prism.Commands;
using Prism.Mvvm;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using CheckScanningSwath.Models;
using CheckScanningSwath.Services;

namespace CheckScanningSwath.ViewModels
{
    public class SwathViewModel : BindableBase
    {
        private readonly SwathHistoryService _historyService;
        private readonly SwathRenderer _renderer = new();

        /// <summary>Raised when the VM needs the code-behind to call RequestRender (after layout).</summary>
        public event Action? RenderRequested;

        /// <summary>Raised when search match index changes, so code-behind can scroll &amp; select.</summary>
        public event Action<int, int>? SearchMatchNavigated;

        public SwathViewModel()
        {
            _historyService = new SwathHistoryService();
            LoadHistoryCommand = new DelegateCommand(LoadHistory);
            NewRecipeCommand = new DelegateCommand(ShowEditor);
            GenerateCommand = new DelegateCommand(GenerateFromEditor);
            FormatJsonCommand = new DelegateCommand(FormatJson);
            DeleteHistoryCommand = new DelegateCommand<SwathHistoryRecord>(DeleteHistory);
            LoadFromHistoryCommand = new DelegateCommand<SwathHistoryRecord>(LoadFromHistory);
            RenameHistoryCommand = new DelegateCommand<SwathHistoryRecord>(StartRename);
            ConfirmRenameCommand = new DelegateCommand(ConfirmRename);
            CancelRenameCommand = new DelegateCommand(CancelRename);
            ConfirmDeleteCommand = new DelegateCommand(ConfirmDelete);
            CancelDeleteCommand = new DelegateCommand(CancelDelete);
            BackToHomeCommand = new DelegateCommand(ShowHome);

            // Side panel commands
            ToggleEditPanelCommand = new DelegateCommand(() => ToggleEditPanel());
            CloseEditPanelCommand = new DelegateCommand(() => CloseEditPanel());
            FormatPanelJsonCommand = new DelegateCommand(() => FormatPanelJson());
            GenerateFromPanelCommand = new DelegateCommand(() => GenerateFromPanel());
            PanelSearchNextCommand = new DelegateCommand(() => NavigateSearchNext());
            PanelSearchPrevCommand = new DelegateCommand(() => NavigateSearchPrev());
        }

        // ==========================================
        // STATE
        // ==========================================
        private enum ViewState { Home, Editor, Canvas }
        private ViewState _currentState = ViewState.Home;

        private Visibility _homeVisible = Visibility.Visible;
        public Visibility HomeVisible { get => _homeVisible; set => SetProperty(ref _homeVisible, value); }

        private Visibility _editorVisible = Visibility.Collapsed;
        public Visibility EditorVisible { get => _editorVisible; set => SetProperty(ref _editorVisible, value); }

        private Visibility _canvasVisible = Visibility.Collapsed;
        public Visibility CanvasVisible { get => _canvasVisible; set => SetProperty(ref _canvasVisible, value); }

        private string _jsonEditorText = "";
        public string JsonEditorText { get => _jsonEditorText; set => SetProperty(ref _jsonEditorText, value); }

        private string _jsonEditorFeedback = "";
        public string JsonEditorFeedback { get => _jsonEditorFeedback; set => SetProperty(ref _jsonEditorFeedback, value); }

        private string _jsonEditorFeedbackType = ""; // "success" or "error"
        public string JsonEditorFeedbackType { get => _jsonEditorFeedbackType; set => SetProperty(ref _jsonEditorFeedbackType, value); }

        private string _statusText = "";
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

        public ObservableCollection<SwathHistoryRecord> HistoryRecords { get; } = new();

        // Rendering
        private WriteableBitmapAdapter? _bitmapSource;
        public WriteableBitmapAdapter? BitmapSource { get => _bitmapSource; set => SetProperty(ref _bitmapSource, value); }

        private string _infoText = "";
        public string InfoText { get => _infoText; set => SetProperty(ref _infoText, value); }

        // ==========================================
        // RENAME MODAL
        // ==========================================
        private Visibility _renameVisible = Visibility.Collapsed;
        public Visibility RenameVisible { get => _renameVisible; set => SetProperty(ref _renameVisible, value); }

        private string _renameInput = "";
        public string RenameInput { get => _renameInput; set => SetProperty(ref _renameInput, value); }

        private string _renameError = "";
        public string RenameError { get => _renameError; set => SetProperty(ref _renameError, value); }

        private long _renameTargetId;

        // ==========================================
        // DELETE CONFIRM MODAL
        // ==========================================
        private Visibility _deleteConfirmVisible = Visibility.Collapsed;
        public Visibility DeleteConfirmVisible { get => _deleteConfirmVisible; set => SetProperty(ref _deleteConfirmVisible, value); }

        private SwathHistoryRecord? _deleteTargetRecord;
        public string DeleteTargetName => _deleteTargetRecord?.Name ?? "";
        public string DeleteConfirmMessage => "This action cannot be undone.";

        // ==========================================
        // SIDE EDIT PANEL
        // ==========================================
        private Visibility _panelVisible = Visibility.Collapsed;
        public Visibility PanelVisible { get => _panelVisible; set => SetProperty(ref _panelVisible, value); }

        /// <summary>Last panel width set by GridSplitter drag. Default 320.</summary>
        private double _panelWidth = 320;
        public double PanelWidth { get => _panelWidth; set => SetProperty(ref _panelWidth, value); }

        private string _panelJsonText = "";
        public string PanelJsonText { get => _panelJsonText; set => SetProperty(ref _panelJsonText, value); }

        private string _panelFeedback = "";
        public string PanelFeedback { get => _panelFeedback; set => SetProperty(ref _panelFeedback, value); }

        private string _panelFeedbackType = "";
        public string PanelFeedbackType { get => _panelFeedbackType; set => SetProperty(ref _panelFeedbackType, value); }

        // Panel search
        private string _panelSearchTerm = "";
        public string PanelSearchTerm
        {
            get => _panelSearchTerm;
            set
            {
                if (SetProperty(ref _panelSearchTerm, value))
                    DoPanelSearch();
            }
        }

        private string _panelSearchCount = "";
        public string PanelSearchCount { get => _panelSearchCount; set => SetProperty(ref _panelSearchCount, value); }

        // Internal search state
        private List<(int start, int end)> _searchMatches = new();
        private int _searchIndex = -1;

        // ==========================================
        // INTERNAL STATE
        // ==========================================
        private long? _currentEditId;
        private bool _isLoadingFromHistory;
        private string _currentRawJson = "";

        // ==========================================
        // COMMANDS
        // ==========================================
        public ICommand LoadHistoryCommand { get; }
        public ICommand NewRecipeCommand { get; }
        public ICommand GenerateCommand { get; }
        public ICommand FormatJsonCommand { get; }
        public ICommand DeleteHistoryCommand { get; }
        public ICommand LoadFromHistoryCommand { get; }
        public ICommand RenameHistoryCommand { get; }
        public ICommand ConfirmRenameCommand { get; }
        public ICommand CancelRenameCommand { get; }
        public ICommand ConfirmDeleteCommand { get; }
        public ICommand CancelDeleteCommand { get; }
        public ICommand BackToHomeCommand { get; }
        public ICommand ToggleEditPanelCommand { get; }
        public ICommand CloseEditPanelCommand { get; }
        public ICommand FormatPanelJsonCommand { get; }
        public ICommand GenerateFromPanelCommand { get; }
        public ICommand PanelSearchNextCommand { get; }
        public ICommand PanelSearchPrevCommand { get; }

        public void Initialize() { LoadHistory(); }

        // ==========================================
        // VIEW STATE
        // ==========================================
        private void SetState(ViewState state)
        {
            _currentState = state;
            HomeVisible = state == ViewState.Home ? Visibility.Visible : Visibility.Collapsed;
            EditorVisible = state == ViewState.Editor ? Visibility.Visible : Visibility.Collapsed;
            CanvasVisible = state == ViewState.Canvas ? Visibility.Visible : Visibility.Collapsed;
        }

        public void ShowHome()
        {
            PanelVisible = Visibility.Collapsed;
            SetState(ViewState.Home);
            LoadHistory();
        }

        public void ShowEditor()
        {
            _currentEditId = null;
            JsonEditorText = "";
            JsonEditorFeedback = "";
            JsonEditorFeedbackType = "";
            StatusText = "Paste Recipe JSON and click Generate";
            SetState(ViewState.Editor);
        }

        // ==========================================
        // HISTORY
        // ==========================================
        private void LoadHistory()
        {
            try
            {
                var records = _historyService.LoadAll();
                HistoryRecords.Clear();
                foreach (var r in records) HistoryRecords.Add(r);
                StatusText = HistoryRecords.Count > 0
                    ? $"{HistoryRecords.Count} saved recipe(s)"
                    : "No saved recipes. Click 'New' to create one.";
            }
            catch (Exception ex)
            {
                StatusText = $"Failed to load history: {ex.Message}";
            }
        }

        private void DeleteHistory(SwathHistoryRecord record)
        {
            if (record == null) return;
            _deleteTargetRecord = record;
            RaisePropertyChanged(nameof(DeleteTargetName));
            RaisePropertyChanged(nameof(DeleteConfirmMessage));
            DeleteConfirmVisible = Visibility.Visible;
        }

        private void ConfirmDelete()
        {
            if (_deleteTargetRecord == null) return;
            _historyService.Delete(_deleteTargetRecord.Id);
            HistoryRecords.Remove(_deleteTargetRecord);
            StatusText = $"Deleted: {_deleteTargetRecord.Name}";
            _deleteTargetRecord = null;
            DeleteConfirmVisible = Visibility.Collapsed;
        }

        private void CancelDelete()
        {
            _deleteTargetRecord = null;
            DeleteConfirmVisible = Visibility.Collapsed;
        }

        private void LoadFromHistory(SwathHistoryRecord record)
        {
            if (record == null) return;
            _isLoadingFromHistory = true;
            _currentEditId = record.Id;
            JsonEditorText = record.Recipe;
            _currentRawJson = record.Recipe.Trim();
            try
            {
                var recipe = SwathRenderer.ParseRecipe(record.Recipe);
                _renderer.LoadRecipe(recipe);
                _renderer.NeedsFitToWindow = true;
                UpdateInfo(recipe);
                SetState(ViewState.Canvas);

                // Sync side panel
                if (PanelVisible == Visibility.Visible)
                    PanelJsonText = _currentRawJson;

                StatusText = $"Loaded: {record.Name}";
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"LoadFromHistory: {recipe.Swaths.Count} swaths, {recipe.WaferSize}mm, invoking RenderRequested at {DateTime.Now:HH:mm:ss.fff}\n");
                // Trigger initial render (matches JS double-RAF after showSwathView)
                RenderRequested?.Invoke();
            }
            catch (Exception ex)
            {
                StatusText = $"Parse error: {ex.Message}";
            }
            _isLoadingFromHistory = false;
        }

        // ==========================================
        // RENAME
        // ==========================================
        private void StartRename(SwathHistoryRecord record)
        {
            if (record == null) return;
            _renameTargetId = record.Id;
            RenameInput = record.Name;
            RenameError = "";
            RenameVisible = Visibility.Visible;
        }

        private void ConfirmRename()
        {
            var name = RenameInput.Trim();
            if (string.IsNullOrEmpty(name))
            {
                RenameError = "Name cannot be empty";
                return;
            }
            try
            {
                _historyService.Rename(_renameTargetId, name);
                RenameVisible = Visibility.Collapsed;
                LoadHistory();
                StatusText = $"Renamed to: {name}";
            }
            catch (Exception ex)
            {
                RenameError = $"Failed: {ex.Message}";
            }
        }

        private void CancelRename()
        {
            RenameVisible = Visibility.Collapsed;
        }

        // ==========================================
        // EDITOR: FORMAT JSON + GENERATE
        // ==========================================
        private void FormatJson()
        {
            JsonEditorFeedback = "";
            JsonEditorFeedbackType = "";

            if (string.IsNullOrWhiteSpace(JsonEditorText))
            {
                JsonEditorFeedback = "JSON is empty";
                JsonEditorFeedbackType = "error";
                return;
            }
            try
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(JsonEditorText);
                JsonEditorText = System.Text.Json.JsonSerializer.Serialize(parsed, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                JsonEditorFeedback = "Format successful";
                JsonEditorFeedbackType = "success";
            }
            catch (Exception ex)
            {
                JsonEditorFeedback = $"Format failed: {ex.Message}";
                JsonEditorFeedbackType = "error";
            }
        }

        private void GenerateFromEditor()
        {
            JsonEditorFeedback = "";
            JsonEditorFeedbackType = "";
            if (string.IsNullOrWhiteSpace(JsonEditorText))
            {
                JsonEditorFeedback = "JSON is empty";
                JsonEditorFeedbackType = "error";
                return;
            }
            try
            {
                var recipe = SwathRenderer.ParseRecipe(JsonEditorText);
                if (recipe.Swaths.Count == 0)
                {
                    JsonEditorFeedback = "No swath data found in JSON";
                    JsonEditorFeedbackType = "error";
                    return;
                }
                _renderer.LoadRecipe(recipe);
                _renderer.NeedsFitToWindow = true;
                _currentRawJson = JsonEditorText.Trim();
                UpdateInfo(recipe);

                // Auto-save
                if (!_isLoadingFromHistory)
                {
                    if (_currentEditId.HasValue)
                        _historyService.Update(_currentEditId.Value, JsonEditorText, recipe.WaferSize);
                    else
                    {
                        string name = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        _currentEditId = _historyService.Save(name, JsonEditorText, recipe.WaferSize);
                    }
                }
                SetState(ViewState.Canvas);

                // Sync side panel
                if (PanelVisible == Visibility.Visible)
                    PanelJsonText = _currentRawJson;

                JsonEditorFeedback = "Generate successful";
                JsonEditorFeedbackType = "success";
                StatusText = $"Generated: {recipe.Swaths.Count} swath(s), {recipe.WaferSize}mm wafer";
                var hasSubscribers = RenderRequested != null;
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"GenerateFromEditor: {recipe.Swaths.Count} swaths, {recipe.WaferSize}mm, RenderRequested has subscribers={hasSubscribers} at {DateTime.Now:HH:mm:ss.fff}\n");
                // Trigger initial render (matches JS double-RAF after showSwathView)
                RenderRequested?.Invoke();
            }
            catch (Exception ex)
            {
                JsonEditorFeedback = $"Generate failed: {ex.Message}";
                JsonEditorFeedbackType = "error";
            }
        }

        // ==========================================
        // SIDE EDIT PANEL
        // ==========================================
        public void ToggleEditPanel()
        {
            if (PanelVisible == Visibility.Visible)
                CloseEditPanel();
            else
                OpenEditPanel();
        }

        public void OpenEditPanel()
        {
            if (!string.IsNullOrEmpty(_currentRawJson))
                PanelJsonText = _currentRawJson;
            PanelFeedback = "";
            PanelFeedbackType = "";
            PanelSearchTerm = "";
            PanelSearchCount = "";
            _searchMatches.Clear();
            _searchIndex = -1;
            PanelVisible = Visibility.Visible;
        }

        public void CloseEditPanel()
        {
            System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt", $"CloseEditPanel called, PanelVisible={PanelVisible} at {DateTime.Now:HH:mm:ss.fff}\n");
            if (!string.IsNullOrWhiteSpace(PanelJsonText))
                _currentRawJson = PanelJsonText.Trim();
            PanelVisible = Visibility.Collapsed;
        }

        private void FormatPanelJson()
        {
            PanelFeedback = "";
            PanelFeedbackType = "";

            if (string.IsNullOrWhiteSpace(PanelJsonText))
            {
                PanelFeedback = "JSON is empty";
                PanelFeedbackType = "error";
                return;
            }
            try
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(PanelJsonText);
                PanelJsonText = System.Text.Json.JsonSerializer.Serialize(parsed, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                PanelFeedback = "Format successful";
                PanelFeedbackType = "success";
            }
            catch (Exception ex)
            {
                PanelFeedback = $"Format failed: {ex.Message}";
                PanelFeedbackType = "error";
            }
        }

        private void GenerateFromPanel()
        {
            PanelFeedback = "";
            PanelFeedbackType = "";

            if (string.IsNullOrWhiteSpace(PanelJsonText))
            {
                PanelFeedback = "JSON is empty";
                PanelFeedbackType = "error";
                return;
            }
            try
            {
                var recipe = SwathRenderer.ParseRecipe(PanelJsonText);
                if (recipe.Swaths.Count == 0)
                {
                    PanelFeedback = "No swath data found in JSON";
                    PanelFeedbackType = "error";
                    return;
                }
                _renderer.LoadRecipe(recipe);
                _renderer.NeedsFitToWindow = true;
                _currentRawJson = PanelJsonText.Trim();
                JsonEditorText = _currentRawJson; // sync back
                UpdateInfo(recipe);

                // Auto-save
                if (_currentEditId.HasValue)
                    _historyService.Update(_currentEditId.Value, PanelJsonText, recipe.WaferSize);
                else
                {
                    string name = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    _currentEditId = _historyService.Save(name, PanelJsonText, recipe.WaferSize);
                }

                StatusText = $"Updated: {recipe.Swaths.Count} swath(s), {recipe.WaferSize}mm wafer";
                PanelFeedback = "Generate successful";
                PanelFeedbackType = "success";
                // Re-render after panel update (matches JS btnGenerateSwathPanel double-RAF)
                RenderRequested?.Invoke();
            }
            catch (Exception ex)
            {
                PanelFeedback = $"Generate failed: {ex.Message}";
                PanelFeedbackType = "error";
            }
        }

        // ==========================================
        // PANEL SEARCH (regex)
        // ==========================================
        private void DoPanelSearch()
        {
            _searchMatches.Clear();
            _searchIndex = -1;

            if (string.IsNullOrEmpty(PanelSearchTerm))
            {
                PanelSearchCount = "";
                return;
            }

            var text = PanelJsonText;
            if (string.IsNullOrEmpty(text))
            {
                PanelSearchCount = "0/0";
                return;
            }

            try
            {
                var escaped = Regex.Escape(PanelSearchTerm);
                var matches = Regex.Matches(text, escaped, RegexOptions.IgnoreCase);
                foreach (Match m in matches)
                    _searchMatches.Add((m.Index, m.Index + m.Length));

                if (_searchMatches.Count == 0)
                {
                    PanelSearchCount = "0/0";
                    return;
                }

                _searchIndex = 0;
                PanelSearchCount = $"1/{_searchMatches.Count}";
            }
            catch
            {
                PanelSearchCount = "0/0";
            }
        }

        private void NavigateSearchNext()
        {
            if (_searchMatches.Count == 0) return;
            _searchIndex = _searchIndex >= _searchMatches.Count - 1 ? 0 : _searchIndex + 1;
            PanelSearchCount = $"{_searchIndex + 1}/{_searchMatches.Count}";
            var m = _searchMatches[_searchIndex];
            SearchMatchNavigated?.Invoke(m.start, m.end);
        }

        private void NavigateSearchPrev()
        {
            if (_searchMatches.Count == 0) return;
            _searchIndex = _searchIndex <= 0 ? _searchMatches.Count - 1 : _searchIndex - 1;
            PanelSearchCount = $"{_searchIndex + 1}/{_searchMatches.Count}";
            var m = _searchMatches[_searchIndex];
            SearchMatchNavigated?.Invoke(m.start, m.end);
        }

        /// <summary>Returns current search match range for code-behind to scroll/select.</summary>
        public (int start, int end)? GetCurrentSearchMatch()
        {
            if (_searchIndex < 0 || _searchIndex >= _searchMatches.Count) return null;
            return _searchMatches[_searchIndex];
        }

        // ==========================================
        // CANVAS INTERACTION
        // ==========================================
        public void HandleCanvasWheel(int canvasW, int canvasH, double mouseX, double mouseY, int delta)
        {
            if (_currentState != ViewState.Canvas || _renderer.CurrentRecipe == null) return;
            _renderer.ZoomAt(mouseX, mouseY, canvasW, canvasH, delta > 0);
            RequestRender(canvasW, canvasH);
        }

        public void HandleCanvasPan(int canvasW, int canvasH, double deltaX, double deltaY)
        {
            if (_currentState != ViewState.Canvas || _renderer.CurrentRecipe == null) return;
            _renderer.PanX += deltaX / _renderer.Zoom;
            _renderer.PanY -= deltaY / _renderer.Zoom;
            RequestRender(canvasW, canvasH);
        }

        public void HandleCanvasDoubleClick(int canvasW, int canvasH)
        {
            if (_currentState != ViewState.Canvas || _renderer.CurrentRecipe == null) return;
            _renderer.FitToWindow(canvasW, canvasH, _renderer.CurrentRecipe.WaferRadius);
            RequestRender(canvasW, canvasH);
        }

        public void RequestRender(int canvasW, int canvasH)
        {
            if (_renderer.NeedsFitToWindow)
            {
                _renderer.FitToWindow(canvasW, canvasH, _renderer.CurrentRecipe?.WaferRadius ?? 150000);
                _renderer.NeedsFitToWindow = false;
            }
            var bmp = _renderer.Render(canvasW, canvasH);
            BitmapSource = new WriteableBitmapAdapter(bmp);
        }

        public void Cleanup()
        {
            _historyService.Dispose();
        }

        private void UpdateInfo(ParsedRecipe r)
        {
            InfoText = $"Wafer: {r.WaferSize}mm | Swaths: {r.Swaths.Count} | " +
                       $"SwathWidth: {r.SwathWidth}µm | Overlap: {r.OverlapPx}px ({r.OverlapUm:F1}µm) | " +
                       $"ScanPixelSize: {r.ScanPixelSize:F1}µm/px";
        }
    }

    // Adapter to expose SKBitmap as a WPF ImageSource
    public class WriteableBitmapAdapter
    {
        public SkiaSharp.SKBitmap Bitmap { get; }
        public WriteableBitmapAdapter(SkiaSharp.SKBitmap bmp) => Bitmap = bmp;
    }
}
