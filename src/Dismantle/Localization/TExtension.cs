using System.Windows.Data;
using System.Windows.Markup;

namespace Dismantle.Localization;

/// <summary>
/// Tłumaczenie w XAML: <c>Text="{l:T settings.title}"</c>. Wiąże tekst z <see cref="Loc"/>,
/// więc po zmianie języka okno odświeża się samo, bez ponownego otwierania.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }

    public TExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
