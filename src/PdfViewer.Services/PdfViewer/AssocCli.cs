using System;

namespace PdfViewer;

public static class AssocCli
{
	public static bool TryRun(string[]? args)
	{
		if (args == null || args.Length < 1)
		{
			return false;
		}
		switch (args[0])
		{
		case "--assoc-install":
			try
			{
				Console.WriteLine("ASSOC_COMMAND=" + FileAssociation.Register());
			}
			catch (Exception ex2)
			{
				Console.WriteLine("ASSOC_FAIL " + ex2.GetType().Name + ": " + ex2.Message);
			}
			return true;
		case "--assoc-uninstall":
			try
			{
				FileAssociation.Unregister(null, onlyIfOwned: true);
				Console.WriteLine("ASSOC_UNREGISTERED");
			}
			catch (Exception ex)
			{
				Console.WriteLine("ASSOC_FAIL " + ex.GetType().Name + ": " + ex.Message);
			}
			return true;
		case "--assoc-status":
			Console.WriteLine(FileAssociation.IsRegistered() ? "ASSOC=registered" : "ASSOC=not-registered");
			return true;
		default:
			return false;
		}
	}
}
