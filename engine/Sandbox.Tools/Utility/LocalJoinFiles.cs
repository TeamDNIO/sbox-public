using System;
using System.IO;
using static Editor.ProjectPublisher;

namespace Editor;

internal static class LocalJoinFiles
{
	internal static HashSet<string> Find( Project project, string sceneJson )
	{
		var gameAssets = project.GetAssetsPath().Replace( '\\', '/' ).TrimEnd( '/' ) + '/';
		var roots = PackageManifest.FindPublishRoots( AssetSystem.All, AssetPaths, [], project.Config.Resources );
		roots.UnionWith( AssetSystem.All.Where( x => x.AbsolutePath.StartsWith( gameAssets, StringComparison.OrdinalIgnoreCase ) ) );

		foreach ( var path in GetReferencedPaths( project, sceneJson ) )
		{
			if ( AssetSystem.FindByPath( path ) is { } asset ) roots.Add( asset );
		}

		var used = PackageManifest.FindReachableAssets( roots, x => Task.FromResult<IEnumerable<Asset>>( x.GetReferences( false ) ) )
			.GetAwaiter().GetResult();

		return used.SelectMany( x => x.GetAdditionalGameFiles().Append( x.GetCompiledFile() ) )
			.Where( x => !string.IsNullOrEmpty( x ) )
			.Select( x => x.NormalizeFilename() )
			.ToHashSet( StringComparer.OrdinalIgnoreCase );
	}

	static IEnumerable<string> AssetPaths( Asset asset ) => [asset.Path, asset.RelativePath];

	static IEnumerable<string> GetReferencedPaths( Project project, string sceneJson )
	{
		foreach ( var path in PackageManifest.GetConfiguredScenePaths( project.Config ) )
			yield return path;

		var settings = Path.Combine( project.GetRootPath(), "ProjectSettings" );
		var files = Directory.Exists( settings ) ? Directory.GetFiles( settings, "*.config" ) : [];

		foreach ( var json in files.Select( File.ReadAllText ).Append( sceneJson ).Where( x => !string.IsNullOrEmpty( x ) ) )
			foreach ( var path in PackageManifest.GetSettingsPaths( json ) )
				yield return path;
	}
}
