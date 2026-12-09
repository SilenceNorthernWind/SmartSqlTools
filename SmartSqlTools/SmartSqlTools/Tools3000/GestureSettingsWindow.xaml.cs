using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 鼠标手势编辑：方向序列、动作、参数与本机脚本。
    /// </summary>
    public partial class GestureSettingsWindow : Window
    {
        private static readonly string[] ActionNames =
        {
            "Launcher", "Screenshot", "Back", "Forward", "Copy", "Paste",
            "ShowDesktop", "OpenPath", "Noop", "Script"
        };

        private readonly Tools3000Config _config;
        private readonly Action<Tools3000Config> _onSave;
        private readonly ObservableCollection<GestureConfig> _items = new ObservableCollection<GestureConfig>();
        private GestureConfig _current;
        private bool _suppress;

        public GestureSettingsWindow(Tools3000Config config, Action<Tools3000Config> onSave)
        {
            InitializeComponent();
            _config = config;
            _onSave = onSave;
            foreach (var gesture in config.Gestures)
            {
                _items.Add(gesture.Clone());
            }
            if (_items.Count == 0)
            {
                _items.Add(new GestureConfig { Pattern = "U", Action = "Launcher" });
            }
            GestureList.ItemsSource = _items;
            CmbAction.ItemsSource = ActionNames;
            Loaded += GestureSettingsWindow_Loaded;
        }

        private void GestureSettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            GestureList.SelectedIndex = 0;
            Activate();
        }

        private void GestureList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _current = GestureList.SelectedItem as GestureConfig;
            _suppress = true;
            if (_current == null)
            {
                TextPattern.Text = string.Empty;
                CmbAction.SelectedItem = null;
                TextArgument.Text = string.Empty;
                TextScript.Text = string.Empty;
            }
            else
            {
                TextPattern.Text = _current.Pattern ?? string.Empty;
                CmbAction.SelectedItem = ActionNames.Contains(_current.Action) ? _current.Action : "Noop";
                TextArgument.Text = _current.Argument ?? string.Empty;
                TextScript.Text = _current.Script ?? string.Empty;
            }
            _suppress = false;
        }

        private void Editor_Changed(object sender, TextChangedEventArgs e)
        {
            if (_suppress || _current == null)
            {
                return;
            }
            _current.Pattern = TextPattern.Text.Trim().ToUpperInvariant();
            _current.Argument = TextArgument.Text.Trim();
            _current.Script = TextScript.Text;
        }

        private void CmbAction_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress || _current == null)
            {
                return;
            }
            _current.Action = CmbAction.SelectedItem as string ?? "Noop";
        }

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var gesture = new GestureConfig { Pattern = string.Empty, Action = "Launcher" };
            _items.Add(gesture);
            GestureList.SelectedItem = gesture;
            TextPattern.Focus();
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_current == null)
            {
                return;
            }
            if (MessageBox.Show("删除该手势？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            var index = _items.IndexOf(_current);
            _items.Remove(_current);
            if (_items.Count == 0)
            {
                _items.Add(new GestureConfig { Pattern = "U", Action = "Launcher" });
            }
            GestureList.SelectedIndex = Math.Min(index, _items.Count - 1);
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var valid = _items.Where(x => !string.IsNullOrWhiteSpace(x.Pattern)).ToList();
            if (valid.Count == 0)
            {
                Oops.Oh("至少保留一个手势");
                return;
            }
            foreach (var gesture in valid)
            {
                gesture.Pattern = gesture.Pattern.Trim().ToUpperInvariant();
                gesture.Action = string.IsNullOrWhiteSpace(gesture.Action) ? "Noop" : gesture.Action;
            }

            _config.Gestures = valid.Select(x => x.Clone()).ToList();
            _onSave?.Invoke(_config);
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
