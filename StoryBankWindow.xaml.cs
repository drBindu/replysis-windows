using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace InterviewCopilot
{
    /// <summary>
    /// Where the candidate writes their stories (StoryBank). Edits are kept in this window and saved together on Done or
    /// on close, so a half-typed story is never searched mid-interview.
    /// </summary>
    public partial class StoryBankWindow : Window
    {
        private sealed class Row : INotifyPropertyChanged
        {
            public string Id = Guid.NewGuid().ToString("N");
            private string _title = "", _text = "";
            public string Title { get => _title; set { _title = value; Raise(); } }
            public string Text { get => _text; set { _text = value; Raise(); } }
            public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "Untitled story" : Title.Trim();
            public string Preview
            {
                get
                {
                    string t = (Text ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
                    return t.Length == 0 ? "Nothing written yet" : t;
                }
            }
            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise()
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTitle)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preview)));
            }
        }

        private readonly ObservableCollection<Row> _rows = new();
        private bool _loading;
        private bool _saved;
        // Saved only when something was actually changed here: closing the window must never rewrite the stories as they
        // happened to be shown (see StoryBank.IsLoaded).
        private bool _dirty;

        public StoryBankWindow()
        {
            InitializeComponent();
            SeeThroughWindow.Prepare(this);   // Windows 10 hides only non-layered windows from a screen share
            StoryList.ItemsSource = _rows;
            if (StoryBank.IsLoaded) Fill();
            else
            {
                // Opened in the first moments after start: the saved stories are still being read.
                EmptyListText.Text = "Loading your stories";
                NewBtn.IsEnabled = ImportBtn.IsEnabled = false;
                Refresh();
                StoryBank.WhenLoaded.ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
                {
                    EmptyListText.Text = "No stories yet. Start with the project you are proudest of, then a time something went wrong.";
                    Fill();
                })), TaskScheduler.Default);
            }
            Closing += (_, _) => SaveOnce();
            Loaded += (_, _) => WindowStealth.SetStealthMode(this, SettingsWindow.GetStealthMode());
        }

        private void Fill()
        {
            _rows.Clear();
            foreach (var s in StoryBank.Stories)
                _rows.Add(new Row { Id = s.Id, Title = s.Title, Text = s.Text });
            if (_rows.Count > 0) StoryList.SelectedIndex = 0;
            Refresh();
        }

        private Row? Current => StoryList.SelectedItem as Row;

        private void Refresh()
        {
            bool any = _rows.Count > 0;
            EmptyListText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            Editor.IsEnabled = Current != null;
            Editor.Opacity = Current != null ? 1 : 0.45;
            int written = _rows.Count(r => !string.IsNullOrWhiteSpace(r.Text));
            CountText.Text = written == 1 ? "1 story" : $"{written} stories";
            // Nothing can be added until the saved stories are in: a story typed while they load was cleared by Fill.
            NewBtn.IsEnabled = StoryBank.IsLoaded && _rows.Count < StoryBank.MaxStories;
            ImportBtn.IsEnabled = StoryBank.IsLoaded;

            _loading = true;
            TitleBox.Text = Current?.Title ?? "";
            StoryTextBox.Text = Current?.Text ?? "";
            _loading = false;
            UpdateHints();
        }

        private void UpdateHints()
        {
            TitleHint.Visibility = string.IsNullOrEmpty(TitleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            TextHint.Visibility = string.IsNullOrEmpty(StoryTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            CharCount.Text = $"{StoryTextBox.Text.Length:N0} of {StoryBank.MaxStoryChars:N0} characters";
        }

        private void StoryList_SelectionChanged(object sender, SelectionChangedEventArgs e) => Refresh();

        private void Field_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateHints();
            if (_loading || Current == null) return;
            _dirty = true;
            // Both fields: the title was never stored, so every story was saved untitled (independent review, 2026-11-29).
            Current.Title = TitleBox.Text;
            Current.Text = StoryTextBox.Text;
            int written = _rows.Count(r => !string.IsNullOrWhiteSpace(r.Text));
            CountText.Text = written == 1 ? "1 story" : $"{written} stories";
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            // Reuse an empty one rather than piling up blanks.
            var blank = _rows.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Text) && string.IsNullOrWhiteSpace(r.Title));
            if (blank == null) { blank = new Row(); _rows.Insert(0, blank); _dirty = true; }
            StoryList.SelectedItem = blank;
            Refresh();
            TitleBox.Focus();
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            var row = Current;
            if (row == null) return;
            if (!string.IsNullOrWhiteSpace(row.Text) &&
                !StealthDialog.Confirm(this, "Delete this story?", $"\"{row.DisplayTitle}\" will be removed from this computer.",
                                       "Delete", "Keep", destructive: true))
                return;
            int i = _rows.IndexOf(row);
            _rows.Remove(row);
            _dirty = true;   // a deletion is a change: without this it was never saved (independent review, 2026-11-29)
            if (_rows.Count > 0) StoryList.SelectedIndex = Math.Min(i, _rows.Count - 1);
            Refresh();
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import stories",
                Filter = "Documents (*.pdf;*.docx;*.txt;*.md)|*.pdf;*.docx;*.txt;*.md",
            };
            if (dlg.ShowDialog(this) != true) return;
            string text;
            try
            {
                string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                text = ext switch
                {
                    ".pdf" => MainWindow.ExtractPdfText(dlg.FileName),
                    ".docx" => MainWindow.ExtractDocxText(dlg.FileName),
                    _ => File.ReadAllText(dlg.FileName),
                };
            }
            catch (Exception ex)
            {
                DebugWindow.Log("STORIES", $"Import failed: {ex.GetType().Name}");
                StealthDialog.Show(this, "Could not read that file", "Try a PDF, Word or text file that is not password protected.");
                return;
            }

            var parts = SplitIntoStories(text, Path.GetFileNameWithoutExtension(dlg.FileName));
            if (parts.Count == 0)
            {
                StealthDialog.Show(this, "Nothing to import", "That file has no readable text.");
                return;
            }
            Row? first = null;
            foreach (var (title, body) in parts)
            {
                if (_rows.Count >= StoryBank.MaxStories) break;
                var row = new Row { Title = title, Text = body };
                _rows.Add(row);
                _dirty = true;
                first ??= row;
            }
            if (first != null) StoryList.SelectedItem = first;
            Refresh();
        }

        /// <summary>
        /// A document becomes stories at its blank lines: each paragraph group up to the size of one story. A short line on
        /// its own that is followed by text is taken as that story's title.
        /// </summary>
        internal static List<(string Title, string Body)> SplitIntoStories(string text, string fallbackTitle)
        {
            var result = new List<(string, string)>();
            var blocks = (text ?? "").Replace("\r", "")
                .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
            string? pendingTitle = null;
            var body = new StringBuilder();
            void Flush()
            {
                string t = body.ToString().Trim();
                if (t.Length > 0)
                    result.Add((pendingTitle ?? $"{fallbackTitle} {result.Count + 1}", t));
                body.Clear();
                pendingTitle = null;
            }
            foreach (string block in blocks)
            {
                bool looksLikeTitle = block.Length <= 80 && !block.Contains('\n') && !block.TrimEnd().EndsWith('.');
                if (looksLikeTitle) { Flush(); pendingTitle = block.TrimEnd(':'); continue; }
                if (body.Length + block.Length + 2 > StoryBank.MaxStoryChars) Flush();
                if (body.Length > 0) body.Append("\n\n");
                body.Append(block.Length > StoryBank.MaxStoryChars ? block[..StoryBank.MaxStoryChars] : block);
            }
            Flush();
            return result;
        }

        private void SaveOnce()
        {
            if (_saved || !_dirty) return;
            _saved = true;
            try
            {
                StoryBank.Save(_rows.Where(r => !string.IsNullOrWhiteSpace(r.Text))
                                    .Select(r => new Story(r.Id, r.Title.Trim(), r.Text.Trim(), DateTime.UtcNow)));
                // For the admin page: how many stories people keep. Never a title or a word of them.
                ActivityDiary.Track("stories_saved", ("count", StoryBank.Stories.Count));
            }
            catch (Exception ex)
            {
                DebugWindow.Log("STORIES", $"Save failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
        }
    }
}
