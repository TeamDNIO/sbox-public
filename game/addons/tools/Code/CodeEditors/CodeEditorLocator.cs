using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Editor.CodeEditors;

/// <summary>
/// Shared executable lookup and launching for code editors, so they all find themselves the same
/// way on Windows, macOS and Linux: whatever is on PATH first, then wherever installers put it.
/// </summary>
internal static class CodeEditorLocator
{
	/// <summary>
	/// The first candidate that exists, or null. Bare names ("code") are looked up on PATH,
	/// anything else is treated as a path, with <c>~</c> and <c>%VARS%</c> expanded. Candidates for
	/// other platforms simply won't exist, so one list covers all of them.
	/// </summary>
	public static string Find( params string[] candidates )
	{
		foreach ( var candidate in candidates )
		{
			if ( candidate.Contains( '/' ) || candidate.Contains( '\\' ) )
			{
				var path = Expand( candidate );
				if ( File.Exists( path ) ) return path;
				continue;
			}

			if ( OnPath( candidate ) is string found ) return found;
		}

		return null;
	}

	/// <summary>
	/// Starts an editor executable, if we found one. Windows batch launchers (code.cmd, rider.bat)
	/// can't be started directly, so they go via cmd.
	/// </summary>
	public static void Launch( string executable, string arguments )
	{
		if ( string.IsNullOrEmpty( executable ) )
		{
			Log.Warning( "Code editor: couldn't find the editor executable." );
			return;
		}

		if ( executable.EndsWith( ".cmd", StringComparison.OrdinalIgnoreCase ) ||
			executable.EndsWith( ".bat", StringComparison.OrdinalIgnoreCase ) )
		{
			arguments = $"/c \"\"{executable}\" {arguments}\"";
			executable = "cmd.exe";
		}

		try
		{
			Process.Start( new ProcessStartInfo
			{
				FileName = executable,
				Arguments = arguments,
				CreateNoWindow = true,
			} );
		}
		catch ( Exception e )
		{
			Log.Error( $"Code editor: failed to launch '{executable}': {e.Message}" );
		}
	}

	/// <summary>
	/// Bring an already-running editor to the front after <see cref="Launch"/>.
	/// Opening a file in an existing Rider/VS Code instance often leaves focus on s&amp;box,
	/// especially under Wayland.
	/// </summary>
	/// <param name="classHints">WM class / process name fragments, e.g. <c>jetbrains-rider</c>, <c>rider</c>.</param>
	public static void RaiseWindow( params string[] classHints )
	{
		if ( classHints is not { Length: > 0 } )
			return;

		var hints = classHints.Where( x => !string.IsNullOrWhiteSpace( x ) ).Distinct( StringComparer.OrdinalIgnoreCase ).ToArray();
		if ( hints.Length == 0 )
			return;

		_ = Task.Run( async () =>
		{
			// Give the IDE a beat to handle the open-file request before we steal focus.
			await Task.Delay( 200 );

			try
			{
				if ( OperatingSystem.IsLinux() )
					TryRaiseLinux( hints );
				else if ( OperatingSystem.IsMacOS() )
					TryRaiseMac( hints );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Code editor: couldn't raise window ({e.Message})" );
			}
		} );
	}

	private static void TryRaiseLinux( string[] hints )
	{
		if ( TryRaiseKWin( hints ) )
			return;

		if ( TryRaiseHyprland( hints ) )
			return;

		TryRaiseXdotool( hints );
	}

	/// <summary>KDE Plasma (X11 and Wayland) via a one-shot KWin script.</summary>
	private static bool TryRaiseKWin( string[] hints )
	{
		var qdbus = OnPath( "qdbus6" ) ?? OnPath( "qdbus" );
		if ( qdbus is null )
			return false;

		var plugin = $"sbox-raise-editor-{Environment.ProcessId}";
		var scriptPath = Path.Combine( Path.GetTempPath(), $"{plugin}.js" );

		try
		{
			var matchExpr = string.Join( " || ", hints.Select( h =>
			{
				var escaped = h.Replace( "\\", "\\\\" ).Replace( "\"", "\\\"" ).ToLowerInvariant();
				return $"cls.indexOf(\"{escaped}\") >= 0 || name.indexOf(\"{escaped}\") >= 0 || cap.toLowerCase().indexOf(\"{escaped}\") >= 0";
			} ) );

			File.WriteAllText( scriptPath,
				"var list = workspace.windowList();\n" +
				"for (var i = 0; i < list.length; ++i) {\n" +
				"  var w = list[i];\n" +
				"  var cls = String(w.resourceClass || \"\").toLowerCase();\n" +
				"  var name = String(w.resourceName || \"\").toLowerCase();\n" +
				"  var cap = String(w.caption || \"\");\n" +
				$"  if ({matchExpr}) {{\n" +
				"    workspace.activeWindow = w;\n" +
				"    break;\n" +
				"  }\n" +
				"}\n",
				new UTF8Encoding( encoderShouldEmitUTF8Identifier: false ) );

			RunQuiet( qdbus, $"org.kde.KWin /Scripting org.kde.kwin.Scripting.unloadScript {plugin}" );
			var load = RunQuiet( qdbus, $"org.kde.KWin /Scripting org.kde.kwin.Scripting.loadScript \"{scriptPath}\" {plugin}" );
			if ( !int.TryParse( load?.Trim(), out var scriptId ) )
				return false;

			RunQuiet( qdbus, $"org.kde.KWin /Scripting/Script{scriptId} org.kde.kwin.Script.run" );
			RunQuiet( qdbus, $"org.kde.KWin /Scripting org.kde.kwin.Scripting.unloadScript {plugin}" );
			return true;
		}
		catch
		{
			return false;
		}
		finally
		{
			try { File.Delete( scriptPath ); } catch { /* ignore */ }
		}
	}

	private static bool TryRaiseHyprland( string[] hints )
	{
		if ( OnPath( "hyprctl" ) is null )
			return false;

		foreach ( var hint in hints )
		{
			var result = RunQuiet( "hyprctl", $"dispatch focuswindow class:{hint}" );
			if ( result is not null )
				return true;
		}

		return false;
	}

	private static bool TryRaiseXdotool( string[] hints )
	{
		if ( OnPath( "xdotool" ) is null )
			return false;

		foreach ( var hint in hints )
		{
			// X11 only — fails quietly under pure Wayland.
			var result = RunQuiet( "xdotool", $"search --onlyvisible --class {hint} windowactivate --sync" );
			if ( !string.IsNullOrWhiteSpace( result ) || result is not null )
			{
				// Also try name match if class failed to find anything useful.
				RunQuiet( "xdotool", $"search --onlyvisible --name {hint} windowactivate --sync" );
				return true;
			}
		}

		return false;
	}

	private static void TryRaiseMac( string[] hints )
	{
		// Rider / VS Code app names for osascript.
		foreach ( var app in new[] { "Rider", "Code", "Visual Studio Code" } )
		{
			if ( !hints.Any( h => app.Contains( h, StringComparison.OrdinalIgnoreCase ) || h.Contains( app, StringComparison.OrdinalIgnoreCase ) ) )
				continue;

			RunQuiet( "osascript", $"-e \"tell application \\\"{app}\\\" to activate\"" );
			return;
		}
	}

	private static string RunQuiet( string fileName, string arguments )
	{
		try
		{
			using var process = Process.Start( new ProcessStartInfo
			{
				FileName = fileName,
				Arguments = arguments,
				CreateNoWindow = true,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			} );

			if ( process is null )
				return null;

			var output = process.StandardOutput.ReadToEnd();
			process.WaitForExit( 2000 );
			return process.ExitCode == 0 ? output : null;
		}
		catch
		{
			return null;
		}
	}

	private static string Expand( string path )
	{
		if ( path.StartsWith( '~' ) )
			path = Environment.GetFolderPath( Environment.SpecialFolder.UserProfile ) + path[1..];

		return Environment.ExpandEnvironmentVariables( path );
	}

	private static string OnPath( string name )
	{
		var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat" } : new[] { "" };

		foreach ( var dir in (Environment.GetEnvironmentVariable( "PATH" ) ?? "")
			.Split( Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries ) )
		{
			foreach ( var extension in extensions )
			{
				var candidate = Path.Combine( dir.Trim().Trim( '"' ), name + extension );
				if ( File.Exists( candidate ) ) return candidate;
			}
		}

		return null;
	}
}
