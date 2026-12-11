using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TuneShelf.Gui;

/// <summary>
/// 編集用の別ウィンドウの共通部分。メイン画面を操作できるまま開く (モードレス) ことも、従来どおりのダイアログとして開くこともできる。
/// ウィンドウ側は今までどおり <c>DialogResult = true</c> で閉じればよい (モードレスのときは結果を覚えて閉じる)。
/// 「キャンセル」「閉じる」(IsCancel) ボタンと Esc でも閉じる。
/// </summary>
public class ToolWindow : Window
{
    private bool _modal;
    private bool? _result;

    private bool _closed;

    public ToolWindow()
    {
        Closed += (_, _) => _closed = true;
        Loaded += (_, _) =>
        {
            foreach (var b in FindAll<Button>(this).Where(b => b.IsCancel))
                b.Click += (_, _) => { if (!_modal && !_closed) Close(); }; // モーダルのときは WPF が閉じる
        };
    }

    /// <summary>ファイルの移動など、途中で閉じてはいけない処理をしているとき true。</summary>
    public virtual bool IsBusy => false;

    /// <summary>ダイアログとして開く (メイン画面は操作できない)。</summary>
    public new bool? ShowDialog()
    {
        _modal = true;
        try { var r = base.ShowDialog(); return r ?? _result; }
        finally { _modal = false; }
    }

    /// <summary>結果を決めて閉じる。</summary>
    public new bool? DialogResult
    {
        get => _result;
        set
        {
            _result = value;
            if (_modal) base.DialogResult = value;
            else Close();
        }
    }

    /// <summary>メイン画面を操作できるまま開き、閉じたら結果 (OK なら true) を返す。</summary>
    public Task<bool> ShowModelessAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        Closed += (_, _) => tcs.TrySetResult(_result == true);
        Show();
        return tcs.Task;
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject d) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(d);
        for (var i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) yield return t;
            foreach (var x in FindAll<T>(c)) yield return x;
        }
    }
}
