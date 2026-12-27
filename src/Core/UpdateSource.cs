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
        public const string Address = @"https://github.com/JC-delasalas/TuneForge/releases/latest/download";

        /// <summary>The public half of the signing key. The private half never goes into the repository.</summary>
        public const string PublicKey = "<RSAKeyValue><Modulus>zSc4AuZYT94/B/5RFICS1EiTPUquk63aWK8pfy3OBGCyDGnoxYgthchrn3OTlWl147Ro5HNgEkjAARFW3LiQgWIOptU+tnH8RxvZhxU27sCd91JVOh6UFPtyJycTsclduHpMbzwZVg7Us4J9C/7vm/RvEFP8kjiV6iSfj1uNVkUQ0jrvAJtBExX0Um9xkDRtUdszdqrnSb1OYI3NUBsw9ll4dB/VbYqW+K9muocprf0RKArnKRh+gBbTEYS67lIpFLrYfv+4lnYiIdiSUbSLLLpf0JLZRQhJQd2OMg5O1rCEnxsUDh31frqY2sih45H+MqLnarlZS3NPVLu5YO7rqVYpF6vjReBr7InyniFd/vlEL5HZS5SATFBRuYNPoGK0aqmBWG+cr0/nFyRdaFndHj9RWiYeJai2Llsu7TjX25+k1PtJ5Prq/snejZv2jc3MDORiGvC32ahsuU8TJLoop2Z9g0OrZQ8NAOnl+eb2Sa9fnOD05TQ8hn2j1kB6Fm+x</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    }
}
