using System.Linq;

namespace PdfViewer.Automation;

public static class AutomationProtocol
{
	public const int ContractVersion = 1;

	public const int MaximumFrameBytes = 4194304;

	public const int MaximumOperationIdLength = 128;

	public const int MaximumSearchQueryUtf16 = 512;

	public static void ValidateOperationId(string? operationId)
	{
		if (operationId != null && (operationId.Length == 0 || operationId.Length > 128 || operationId.Any((char c) =>
		{
			bool flag = char.IsAsciiLetterOrDigit(c);
			if (!flag)
			{
				bool flag2;
				switch (c)
				{
				case '-':
				case '.':
				case ':':
				case '_':
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = flag2;
			}
			return !flag;
		})))
		{
			throw new AutomationException("INVALID_OPERATION_ID", "operationId 必须为 1–128 个 ASCII 字母、数字或 - _ . :。");
		}
	}
}
