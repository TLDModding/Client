namespace TLDWorkshop.Core.Game;

internal static class GameEngineDetector
{
	// Godot can append a game's files to its exe, and such an exe ends with this.
	private static ReadOnlySpan<byte> GodotPackMark => "GDPC"u8;

	public static GameEngine Detect(string gameDirectory, string executableFileName)
	{
		try
		{
			using FileStream exe = new(Path.Combine(gameDirectory, executableFileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			Span<byte> end = stackalloc byte[GodotPackMark.Length];

			if (exe.Length < end.Length)
			{
				return GameEngine.Unity;
			}

			exe.Seek(-end.Length, SeekOrigin.End);
			exe.ReadExactly(end);

			// The exe decides, because files of the Unity game that Steam did not install are left behind when it switches.
			return end.SequenceEqual(GodotPackMark) ? GameEngine.Godot : GameEngine.Unity;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Steam may be part way through writing it. The Unity game cannot be there without its assembly.
			string assembly = new GameInstall { InstallDirectory = gameDirectory }.GameAssemblyPath;

			return File.Exists(assembly) ? GameEngine.Unity : GameEngine.Godot;
		}
	}
}
