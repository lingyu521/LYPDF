using System.Reflection;

namespace PdfViewer;

public static class ProductInfo
{
	public static string Version { get; }

	private static readonly (string Chinese, string English) ReleaseStage;

	public static string StageLabel => ReleaseStage.Chinese;

	public static string Stage => $"{ReleaseStage.Chinese} / {ReleaseStage.English}";

	public static string Caption => "LYPDF " + Version + " · " + Stage;

	static ProductInfo()
	{
		AssemblyInformationalVersionAttribute? customAttribute = typeof(ProductInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
		Version = ((customAttribute != null) ? customAttribute.InformationalVersion.Split('+')[0] : null) ?? "unknown";
		ReleaseStage = Version switch
		{
			var version when version.Contains("-alpha.", System.StringComparison.Ordinal) => ("内部测试版", "INTERNAL TEST"),
			var version when version.Contains("-beta.", System.StringComparison.Ordinal) => ("测试发布版", "BETA TEST RELEASE"),
			var version when version.Contains("-rc.", System.StringComparison.Ordinal) => ("候选版", "RELEASE CANDIDATE"),
			_ => ("正式版", "RELEASE")
		};
	}
}
