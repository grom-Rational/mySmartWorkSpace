using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.App.Localization;

/// <summary>
/// Raises <see cref="Revision"/> on the UI thread whenever the language is switched, so bindings re-evaluate.
/// Views subscribe through <see cref="PropertyChangedEventManager"/> (weak), so they do not leak.
/// </summary>
public sealed class LocNotifier : INotifyPropertyChanged
{
    private int _revision;

    private LocNotifier()
    {
        Loc.Changed += (_, _) =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                Bump();
            }
            else
            {
                dispatcher.BeginInvoke(Bump);
            }
        };
    }

    public static LocNotifier Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Revision => _revision;

    private void Bump()
    {
        _revision++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Revision)));
    }
}

/// <summary>The text of one XAML spot in both languages; <see cref="Value"/> follows the current language.</summary>
public sealed class LocText : INotifyPropertyChanged
{
    private readonly string _de;
    private readonly string _en;

    public LocText(string de, string en)
    {
        _de = de;
        _en = en;
        PropertyChangedEventManager.AddHandler(LocNotifier.Instance, OnLanguageChanged, nameof(LocNotifier.Revision));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Value => Loc.T(_de, _en);

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
}

/// <summary>Shows the fixed projects ("Allgemein", "Archiv") in the interface language; other names as they are. The second value only triggers re-evaluation.</summary>
public sealed class ProjectNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        ViewModels.MainViewModel.ProjectDisplayName(values.Length > 0 ? values[0] as string ?? string.Empty : string.Empty);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Text in both languages that switches live: <c>Text="{loc:L De='Neuer Chat', En='New chat'}"</c>.
/// Works for any string property (Text, Content, Header, ToolTip, Title, InputGestureText).
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LExtension : MarkupExtension
{
    public LExtension()
    {
    }

    public LExtension(string de, string en)
    {
        De = de;
        En = en;
    }

    public string De { get; set; } = string.Empty;

    public string En { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding(nameof(LocText.Value)) { Source = new LocText(De, En), Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
