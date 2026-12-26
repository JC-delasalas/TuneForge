namespace TuneForge.Core
{
    /// <summary>
    /// Where updates come from and who may make them. Written by tools\set-up-updates.ps1.
    ///
    /// Both values are compiled in on purpose. If they were settings, any program running as the user
    /// could point TuneForge at its own "update", which would then be installed as administrator.
    /// </summary>
    public static class UpdateSource
    {
        /// <summary>An https address or a local folder that holds update.json. Empty: updates are not set up.</summary>
        public const string Address = "";

        /// <summary>The public half of the signing key. The private half never goes into the repository.</summary>
        public const string PublicKey = "";
    }
}
