using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Automation;

public interface IAutomationBackend
{
	Task<JsonElement> InvokeAsync(string toolName, JsonElement arguments, AutomationCallContext context, CancellationToken cancellationToken);
}
