using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace Markio.Ui;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(args =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new MarkioApp();
        });
    }
}

/// <summary>没有 XAML 就没有替我们生成的类型表，系统控件的由它自己报上来。</summary>
public sealed partial class MarkioApp : IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider types = new();

    public IXamlType GetXamlType(Type type) => types.GetXamlType(type);

    public IXamlType GetXamlType(string fullName) => types.GetXamlType(fullName);

    public XmlnsDefinition[] GetXmlnsDefinitions() => types.GetXmlnsDefinitions();
}
