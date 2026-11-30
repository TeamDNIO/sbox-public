using NativeEngine;
using Sandbox.Utility;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Sandbox.Engine;

/// <summary>
/// Focus, mouse capture and text-input policy for the game and editor play surface.
/// </summary>
[SkipHotload]
internal static class WindowInput
{
	static bool initialized, active, focused, relative, imeAllowed, noIme;
	static IntPtr editorWindow, focusWindow, editorNativeWindow, focusNativeWindow;
	static IntPtr InputWindow => editorWindow != IntPtr.Zero ? editorWindow : GameWindow.Current?.Handle ?? IntPtr.Zero;

	internal static void Initialize()
	{
		if ( Application.IsHeadless ) return;
		initialized = true;
		active = focused = relative = false;
		editorWindow = focusWindow = editorNativeWindow = focusNativeWindow = IntPtr.Zero;
		noIme = CommandLine.HasSwitch( "-noime" );
		imeAllowed = !noIme;
		Sdl.SetHint( "SDL_TOUCH_MOUSE_EVENTS", "0" );
		// Each window owns its close policy, including panels which cancel or hide on close.
		Sdl.SetHint( "SDL_QUIT_ON_LAST_WINDOW_CLOSE", "0" );
		Sdl.SetHint( "SDL_IME_IMPLEMENTED_UI", "composition" );
		if ( !Application.IsHeadless )
		{
			SdlWindow.WarnIfFailed( Sdl.DisableScreenSaver() );
			SdlCursors.Initialize();
		}
		InputSystem.SetGameFocus( focused );
	}

	internal static bool HasMouseFocus() => focused;
	internal static bool IsAppActive() => active;
	internal static bool GetRelativeMouseMode() => relative;
	internal static IntPtr GetEditorMainWindow() => editorWindow;

	internal static void SetEditorMainWindow( IntPtr hwnd )
	{
		InputSystem.SetEditorMainWindow( hwnd );
		editorWindow = GameWindowNative.FromNativeHandle( hwnd );
		editorNativeWindow = hwnd;
		SelectX11Input( editorWindow, hwnd );
	}

	[DllImport( "libX11.so.6" )]
	private static extern int XSelectInput( IntPtr display, nuint window, nint eventMask );

	[DllImport( "libX11.so.6" )]
	private static extern int XFlush( IntPtr display );

	internal static void SelectX11Input( IntPtr sdlWindow, IntPtr xWindow )
	{
		if ( !OperatingSystem.IsLinux() || sdlWindow == IntPtr.Zero )
			return;

		var display = Sdl.GetPointerProperty( Sdl.GetWindowProperties( sdlWindow ), "SDL.window.x11.display", IntPtr.Zero );
		if ( display == IntPtr.Zero )
			return;

		const nint KeyPressMask = 1 << 0, KeyReleaseMask = 1 << 1, EnterWindowMask = 1 << 4, LeaveWindowMask = 1 << 5,
			PointerMotionMask = 1 << 6, KeymapStateMask = 1 << 14, ExposureMask = 1 << 15, StructureNotifyMask = 1 << 17,
			FocusChangeMask = 1 << 21, PropertyChangeMask = 1 << 22;

		XSelectInput( display, (nuint)(nint)xWindow, KeyPressMask | KeyReleaseMask | EnterWindowMask | LeaveWindowMask | PointerMotionMask
			| KeymapStateMask | ExposureMask | StructureNotifyMask | FocusChangeMask | PropertyChangeMask );
		XFlush( display );
	}

	static unsafe void SelectX11Keys()
	{
		if ( !OperatingSystem.IsLinux() || editorWindow == IntPtr.Zero || editorNativeWindow == IntPtr.Zero )
			return;

		var display = Sdl.GetPointerProperty( Sdl.GetWindowProperties( editorWindow ), "SDL.window.x11.display", IntPtr.Zero );
		if ( display == IntPtr.Zero )
			return;

		XSync( display, 0 );
		var errorHandler = XSetErrorHandler( (IntPtr)(delegate* unmanaged[Cdecl]< IntPtr, IntPtr, int >)&IgnoreX11Error );
		keyWindows.Clear();
		SelectX11Keys( display, (nuint)(nint)editorNativeWindow );
		XSync( display, 0 );
		XSetErrorHandler( errorHandler );

		SDL_SetX11EventHook( (IntPtr)(delegate* unmanaged[Cdecl]< IntPtr, X11Event*, byte >)&OnX11Event, IntPtr.Zero );
	}

	static unsafe void SelectX11Keys( IntPtr display, nuint parent )
	{
		if ( XQueryTree( display, parent, out _, out _, out var children, out var count ) == 0 || children == null )
			return;

		const nint KeyMasks = 1 << 0 | 1 << 1;

		for ( var i = 0; i < count; i++ )
		{
			var window = children[i];
			if ( XGetWindowAttributes( display, window, out var attributes ) == 0 )
				continue;

			if ( window != (nuint)(nint)focusNativeWindow )
			{
				XSelectInput( display, window, attributes.YourEventMask | KeyMasks );
				keyWindows.Add( window );
			}

			SelectX11Keys( display, window );
		}

		XFree( children );
	}

	static readonly HashSet<nuint> keyWindows = new();

	[StructLayout( LayoutKind.Explicit, Size = 192 )]
	struct X11Event
	{
		[FieldOffset( 0 )] public int Type;
		[FieldOffset( 32 )] public nuint Window;
	}

	[StructLayout( LayoutKind.Explicit, Size = 136 )]
	struct X11WindowAttributes
	{
		[FieldOffset( 104 )] public nint YourEventMask;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static unsafe byte OnX11Event( IntPtr userData, X11Event* e )
	{
		const int KeyPress = 2, KeyRelease = 3;

		if ( focused && e->Type is KeyPress or KeyRelease && keyWindows.Contains( e->Window ) )
			e->Window = (nuint)(nint)editorNativeWindow;

		return 1;
	}

	[UnmanagedCallersOnly( CallConvs = [typeof( CallConvCdecl )] )]
	static int IgnoreX11Error( IntPtr display, IntPtr error ) => 0;

	[DllImport( "libSDL3.so.0" )]
	private static extern void SDL_SetX11EventHook( IntPtr callback, IntPtr userData );

	[DllImport( "libX11.so.6" )]
	private static extern unsafe int XQueryTree( IntPtr display, nuint window, out nuint root, out nuint parent, out nuint* children, out uint count );

	[DllImport( "libX11.so.6" )]
	private static extern int XGetWindowAttributes( IntPtr display, nuint window, out X11WindowAttributes attributes );

	[DllImport( "libX11.so.6" )]
	private static extern unsafe int XFree( void* data );

	[DllImport( "libX11.so.6" )]
	private static extern int XSync( IntPtr display, int discard );

	[DllImport( "libX11.so.6" )]
	private static extern IntPtr XSetErrorHandler( IntPtr handler );

	internal static void OnEditorGameFocusChange( IntPtr hwnd, bool value )
	{
		if ( !initialized || Application.IsUnitTest ) return;
		focusWindow = value ? GameWindowNative.FromNativeHandle( hwnd ) : IntPtr.Zero;
		focusNativeWindow = value ? hwnd : IntPtr.Zero;
		UpdateApplicationState( forceFocusUpdate: true );
	}

	/// <summary>
	/// Reads activation from the host and keeps game focus separate from application activation.
	/// </summary>
	internal static void UpdateApplicationState( bool forceFocusUpdate = false )
	{
		if ( !initialized || Application.IsUnitTest ) return;
		var tools = IToolsDll.Current;
		var window = Sdl.GetKeyboardFocus();
		var panelFocused = window != IntPtr.Zero && Sandbox.UI.PanelWindows.Find( window ) is not null;
		var hostActive = tools?.IsApplicationActive ?? (window != IntPtr.Zero);
		var isActive = hostActive || panelFocused;
		var gameWindow = GameWindow.Current?.Handle ?? IntPtr.Zero;
		var hasFocus = hostActive && !panelFocused && (tools is not null ? focusWindow != IntPtr.Zero : gameWindow != IntPtr.Zero && window == gameWindow);
		if ( !forceFocusUpdate && active == isActive && focused == hasFocus ) return;
		active = isActive;
		if ( !active ) Sdl.SetModState( 0 );
		SetFocus( hasFocus );
	}

	static void SetFocus( bool value )
	{
		focused = value;
		InputSystem.SetGameFocus( focused );
		InputRouter.OnWindowActive( focused );
		if ( focused ) SdlCursors.Restore();
		else
		{
			SetRelativeMouseMode( false );
			SdlCursors.ShowArrow();
		}
	}

	internal static void SetRelativeMouseMode( bool value )
	{
		if ( !initialized || Application.IsUnitTest ) return;

		// Focus can change while loading or running editor callbacks, after the last event poll.
		// Releasing capture must remain unconditional, including when SetFocus calls back here.
		if ( value ) UpdateApplicationState();

		var window = InputWindow;
		value &= active && focused;
		var actual = SdlWindow.SetRelativeMouseMode( window, value );
		if ( relative == actual ) return;
		relative = actual;
		if ( relative ) SelectX11Keys();
		IToolsDll.Current?.SetRelativeMouseOverride( relative );
	}

	internal static void SetIMEAllowed( bool value )
	{
		if ( !initialized || noIme || imeAllowed == value ) return;
		var window = InputWindow;
		if ( window == IntPtr.Zero ) return;
		if ( OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() )
		{
			if ( !value ) SdlWindow.WarnIfFailed( Sdl.ClearComposition( window ) );
		}
		else if ( !(value ? Sdl.StartTextInput( window ) : Sdl.StopTextInput( window )) )
		{
			Log.Warning( $"Couldn't change SDL text input: {Sdl.GetError()}" );
			return;
		}
		imeAllowed = value;
		if ( !value )
		{
			var area = new Sdl.Rect();
			Sdl.SetTextInputArea( window, ref area, 0 );
		}
	}

	/// <summary>
	/// Set the caret rectangle in SDL window coordinates relative to the game/play window, translating to the editor top-level window when needed.
	/// </summary>
	internal static void SetIMETextLocation( int x, int y, int width, int height )
	{
		if ( !initialized || !imeAllowed || InputWindow == IntPtr.Zero ) return;
		// The editor text-input window is the top level, while the caret is relative to the play widget.
		var surfaceWindow = focusWindow != IntPtr.Zero ? focusWindow : GameWindow.Current?.Handle ?? IntPtr.Zero;
		if ( surfaceWindow != IntPtr.Zero && surfaceWindow != InputWindow )
		{
			if ( !Sdl.GetWindowPosition( surfaceWindow, out var sx, out var sy ) ||
				!Sdl.GetWindowPosition( InputWindow, out var wx, out var wy ) ) return;
			x += sx - wx;
			y += sy - wy;
		}
		var area = new Sdl.Rect { X = x, Y = y, Width = width, Height = height };
		Sdl.SetTextInputArea( InputWindow, ref area, 0 );
	}

	internal static void SetCursorPosition( int x, int y, IntPtr window )
	{
		if ( !initialized ) return;

		UpdateApplicationState();
		if ( !active || !focused ) return;

		if ( window == IntPtr.Zero ) window = focusWindow;
		if ( window != IntPtr.Zero ) Sdl.WarpMouseInWindow( window, x, y );
	}

	internal static void OnWindowDestroyed( IntPtr window )
	{
		if ( !initialized || (window != editorWindow && window != focusWindow) ) return;
		SetFocus( false );
		if ( editorWindow == window ) { editorWindow = IntPtr.Zero; editorNativeWindow = IntPtr.Zero; }
		if ( focusWindow == window ) { focusWindow = IntPtr.Zero; focusNativeWindow = IntPtr.Zero; }
	}

	internal static void Shutdown()
	{
		if ( !initialized ) return;
		SetRelativeMouseMode( false );
		initialized = active = focused = relative = false;
		InputSystem.SetGameFocus( focused );
		editorWindow = focusWindow = editorNativeWindow = focusNativeWindow = IntPtr.Zero;
		SdlCursors.Shutdown();
		if ( !Application.IsHeadless ) SdlWindow.WarnIfFailed( Sdl.EnableScreenSaver() );
	}
}
