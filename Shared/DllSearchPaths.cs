// Compiled into every project (Directory.Build.props). Every native DLL these apps call is a Windows system DLL,
// so P/Invoke loads them from System32 only, never from the app's folder or the current folder.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
