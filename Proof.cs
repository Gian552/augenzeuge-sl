using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Math.EC;
using ECPoint = Org.BouncyCastle.Math.EC.ECPoint;
using Org.BouncyCastle.Security;

namespace Augenzeuge
{
    internal static class Proof
    {
        public sealed class Result
        {
            public string R, A, E;
        }

        public static string Commit(byte[] nonce, string token) => Hex(Sha256(Join(Channel.Utf8("ccs-commit|"), nonce, Channel.Utf8(token))));

        public static Result Create(string token, string signature, ECPublicKeyParameters key, string context)
        {
            ECDomainParameters d = key.Parameters;
            BigInteger n = d.N;
            if (n.BitLength != 521)
                throw new NotSupportedException("Unexpected curve in the Northwood key.");
            var seq = (Asn1Sequence)Asn1Object.FromByteArray(Convert.FromBase64String(signature));
            BigInteger r = ((DerInteger)seq[0]).PositiveValue, s = ((DerInteger)seq[1]).PositiveValue;
            var z = new BigInteger(1, Sha256(Channel.Utf8(token)));

            BigInteger w = s.ModInverse(n);
            ECPoint R = ECAlgorithms.SumOfTwoMultiplies(d.G, z.Multiply(w).Mod(n), key.Q, r.Multiply(w).Mod(n)).Normalize();
            if (R.IsInfinity || !R.AffineXCoord.ToBigInteger().Mod(n).Equals(r))
                throw new CryptographicException("The token signature is invalid.");
            ECPoint T = R.Multiply(s).Normalize();

            var random = new SecureRandom();
            BigInteger k;
            do
                k = new BigInteger(n.BitLength, random);
            while (k.SignValue == 0 || k.CompareTo(n) >= 0);
            ECPoint A = R.Multiply(k).Normalize();
            BigInteger c = Challenge(context, key.Q.Normalize(), R, T, A, z, n);
            return new Result { R = Hex(R.GetEncoded(false)), A = Hex(A.GetEncoded(false)), E = k.Add(c.Multiply(s)).Mod(n).ToString(16) };
        }

        private static BigInteger Challenge(string context, ECPoint q, ECPoint r, ECPoint t, ECPoint a, BigInteger z, BigInteger n)
        {
            using var h = SHA512.Create();
            byte[] zb = new byte[32], raw = z.ToByteArrayUnsigned();
            Buffer.BlockCopy(raw, 0, zb, 32 - raw.Length, raw.Length);
            return new BigInteger(1, h.ComputeHash(Join(Channel.Utf8("ccs-pok-v1|" + context + "|"), q.GetEncoded(false), r.GetEncoded(false), t.GetEncoded(false), a.GetEncoded(false), zb))).Mod(n);
        }

        private static byte[] Sha256(byte[] b)
        {
            using var h = SHA256.Create();
            return h.ComputeHash(b);
        }

        private static byte[] Join(params byte[][] parts)
        {
            using var m = new MemoryStream();
            foreach (byte[] p in parts)
                m.Write(p, 0, p.Length);
            return m.ToArray();
        }

        internal static string Hex(byte[] b)
        {
            var s = new StringBuilder(b.Length * 2);
            foreach (byte x in b)
                s.Append(x.ToString("x2"));
            return s.ToString();
        }
    }
}
