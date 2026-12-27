using System.Reflection;

// The one place the version number is written. Every program of TuneForge compiles this file.
// tools\release.ps1 changes it when a new version is made.
[assembly: AssemblyVersion(TuneForge.Release.Number + ".0")]
[assembly: AssemblyFileVersion(TuneForge.Release.Number + ".0")]

namespace TuneForge
{
    static class Release
    {
        internal const string Number = "1.1.1";
    }
}
