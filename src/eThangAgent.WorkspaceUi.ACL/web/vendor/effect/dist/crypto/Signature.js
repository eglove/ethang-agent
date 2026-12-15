/**
 * Digital signatures: Ed25519, ECDSA on P-256, P-384 and P-521, RSA-PSS,
 * RSASSA-PKCS1-v1_5, and ML-DSA-44, ML-DSA-65 and ML-DSA-87.
 *
 * The {@link Signature} service generates key pairs, signs, verifies, and
 * computes a private key's public key. The top-level {@link privateKey},
 * {@link publicKey}, {@link privateKeyFromCryptoKey},
 * {@link publicKeyFromCryptoKey}, and {@link toBytes} functions build and
 * export keys without a service.
 *
 * The hash is part of the algorithm. ECDSA P-256, P-384 and P-521 sign with
 * SHA-256, SHA-384 and SHA-512, as JOSE ES256, ES384 and ES512 do. RSA
 * algorithms come from {@link rsaPss} and {@link rsaPkcs1v15}, with pre-made
 * values such as {@link rsaPssSha256}.
 *
 * Keys are opaque. They hold either bytes or a `CryptoKey`, display only their
 * algorithm, and compare by reference. The bytes are:
 *
 * - Ed25519: the 32-byte seed and the 32-byte public key;
 * - ECDSA: PKCS#8 for private keys, and the uncompressed SEC1 point for public
 *   keys;
 * - RSA: PKCS#8 and SPKI DER;
 * - ML-DSA: the 32-byte seed and the raw FIPS 204 public key.
 *
 * Only Ed25519 and ML-DSA private keys and Ed25519, ECDSA and ML-DSA public
 * keys have a raw constructor. Other keys come from
 * `Signature.generateKeyPair`, `CryptoKey`s, or key formats.
 *
 * **Gotchas**
 *
 * - Ed25519 needs Chrome 137, Firefox 129, or Safari 17. There is no
 *   fallback for older browsers.
 * - ML-DSA needs Node 24.7 or Chrome 155. Firefox and Safari do not have it,
 *   and runtimes without it fail with an `Unsupported` reason.
 * - Ed25519 and ML-DSA keys are generated from `SecureRandom` bytes, so a
 *   seeded `SecureRandom` reproduces them. ECDSA and RSA key generation, and
 *   ECDSA, RSA-PSS and ML-DSA signatures, use WebCrypto's own randomness and
 *   cannot be seeded. Test them with round trips such as
 *   `verify(sign(data))`.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Layer from "../Layer.js";
import * as Predicate from "../Predicate.js";
import * as CryptoError from "./CryptoError.js";
import * as Digest from "./Digest.js";
import * as Asymmetric from "./internal/asymmetric.js";
import * as KeyModel from "./internal/key.js";
import * as internal from "./internal/webCrypto.js";
import * as SecureRandom from "./SecureRandom.js";
import * as WebCrypto from "./WebCrypto.js";
const PrivateKeyTypeId = "~effect/crypto/Signature/PrivateKey";
const PublicKeyTypeId = "~effect/crypto/Signature/PublicKey";
/**
 * Ed25519 (RFC 8032).
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const ed25519 = {
  _tag: "Ed25519",
  name: "ed25519"
};
/**
 * ECDSA on P-256 with SHA-256 (JOSE ES256), with 64-byte signatures.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const ecdsaP256 = {
  _tag: "Ecdsa",
  name: "ecdsaP256",
  namedCurve: "P-256",
  hash: Digest.sha256
};
/**
 * ECDSA on P-384 with SHA-384 (JOSE ES384), with 96-byte signatures.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const ecdsaP384 = {
  _tag: "Ecdsa",
  name: "ecdsaP384",
  namedCurve: "P-384",
  hash: Digest.sha384
};
/**
 * ECDSA on P-521 with SHA-512 (JOSE ES512), with 132-byte signatures.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const ecdsaP521 = {
  _tag: "Ecdsa",
  name: "ecdsaP521",
  namedCurve: "P-521",
  hash: Digest.sha512
};
/**
 * ML-DSA-44, with 1312-byte public keys and 2420-byte signatures.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.2.0
 */
export const mlDsa44 = {
  _tag: "MlDsa",
  name: "mlDsa44",
  parameterSet: 44
};
/**
 * ML-DSA-65, with 1952-byte public keys and 3309-byte signatures.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.2.0
 */
export const mlDsa65 = {
  _tag: "MlDsa",
  name: "mlDsa65",
  parameterSet: 65
};
/**
 * ML-DSA-87, with 2592-byte public keys and 4627-byte signatures.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.2.0
 */
export const mlDsa87 = {
  _tag: "MlDsa",
  name: "mlDsa87",
  parameterSet: 87
};
/**
 * Builds an RSA-PSS algorithm for a hash and a modulus length in bits.
 *
 * **Details**
 *
 * MGF1 uses the same hash. The salt length defaults to the hash's output
 * length.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPss = options => ({
  _tag: "RsaPss",
  name: `rsaPss${Digest.nameSuffix(options.hash)}`,
  hash: options.hash,
  modulusLength: options.modulusLength,
  saltLength: options.saltLength ?? options.hash.outputLength
});
/**
 * Builds an RSASSA-PKCS1-v1_5 algorithm for a hash and a modulus length in
 * bits.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPkcs1v15 = options => ({
  _tag: "RsaPkcs1v15",
  name: `rsaPkcs1v15${Digest.nameSuffix(options.hash)}`,
  hash: options.hash,
  modulusLength: options.modulusLength
});
/**
 * RSA-PSS with SHA-256 (JOSE PS256), generating 3072-bit keys.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPssSha256 = /*#__PURE__*/rsaPss({
  hash: Digest.sha256,
  modulusLength: 3072
});
/**
 * RSA-PSS with SHA-384 (JOSE PS384), generating 3072-bit keys.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPssSha384 = /*#__PURE__*/rsaPss({
  hash: Digest.sha384,
  modulusLength: 3072
});
/**
 * RSA-PSS with SHA-512 (JOSE PS512), generating 3072-bit keys.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPssSha512 = /*#__PURE__*/rsaPss({
  hash: Digest.sha512,
  modulusLength: 3072
});
/**
 * RSASSA-PKCS1-v1_5 with SHA-256 (JOSE RS256), generating 3072-bit keys.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPkcs1v15Sha256 = /*#__PURE__*/rsaPkcs1v15({
  hash: Digest.sha256,
  modulusLength: 3072
});
/**
 * RSASSA-PKCS1-v1_5 with SHA-384 (JOSE RS384), generating 3072-bit keys.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPkcs1v15Sha384 = /*#__PURE__*/rsaPkcs1v15({
  hash: Digest.sha384,
  modulusLength: 3072
});
/**
 * RSASSA-PKCS1-v1_5 with SHA-512 (JOSE RS512), generating 3072-bit keys.
 *
 * @stability unstable
 * @category algorithms
 * @since 4.0.0
 */
export const rsaPkcs1v15Sha512 = /*#__PURE__*/rsaPkcs1v15({
  hash: Digest.sha512,
  modulusLength: 3072
});
const PrivateKeyProto = /*#__PURE__*/KeyModel.redactedProto(PrivateKeyTypeId, "Signature.PrivateKey");
const PublicKeyProto = /*#__PURE__*/KeyModel.redactedProto(PublicKeyTypeId, "Signature.PublicKey");
/**
 * Checks whether a value is a {@link PrivateKey}.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isPrivateKey = u => Predicate.hasProperty(u, PrivateKeyTypeId);
/**
 * Checks whether a value is a {@link PublicKey}.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isPublicKey = u => Predicate.hasProperty(u, PublicKeyTypeId);
// FIPS 204 sizes, and the last arc of the RFC 9881 OID 2.16.840.1.101.3.4.3.x.
const mlDsaSizes = {
  44: {
    publicKey: 1312,
    signature: 2420,
    oid: 17
  },
  65: {
    publicKey: 1952,
    signature: 3309,
    oid: 18
  },
  87: {
    publicKey: 2592,
    signature: 4627,
    oid: 19
  }
};
const mlDsaName = algorithm => `ML-DSA-${algorithm.parameterSet}`;
// The RFC 9881 AlgorithmIdentifier, which has no parameters.
const mlDsaIdentifier = oid => [48, 11, 6, 9, 96, 134, 72, 1, 101, 3, 4, 3, oid];
const specOf = algorithm => {
  const base = {
    privateUsages: ["sign"],
    publicUsages: ["verify"]
  };
  switch (algorithm._tag) {
    case "Ed25519":
      return {
        ...base,
        name: "Ed25519",
        importParams: {
          name: "Ed25519"
        },
        seedPrefix: Asymmetric.ed25519Prefix,
        publicFormat: "raw"
      };
    case "Ecdsa":
      return {
        ...base,
        name: "ECDSA",
        importParams: {
          name: "ECDSA",
          namedCurve: algorithm.namedCurve
        },
        seedPrefix: undefined,
        publicFormat: "raw",
        check: Asymmetric.checkNamedCurve(algorithm.namedCurve)
      };
    case "RsaPss":
    case "RsaPkcs1v15":
      {
        const name = algorithm._tag === "RsaPss" ? "RSA-PSS" : "RSASSA-PKCS1-v1_5";
        return {
          ...base,
          name,
          importParams: {
            name,
            hash: algorithm.hash.name
          },
          seedPrefix: undefined,
          publicFormat: "spki",
          check: Asymmetric.checkHash(algorithm.hash.name)
        };
      }
    case "MlDsa":
      {
        const name = mlDsaName(algorithm);
        const {
          oid,
          publicKey
        } = mlDsaSizes[algorithm.parameterSet];
        // The PKCS#8 and SPKI prefixes of the seed and the raw public key.
        const spkiLength = publicKey + 18;
        return {
          ...base,
          name,
          importParams: {
            name
          },
          seedPrefix: Uint8Array.of(48, 52, 2, 1, 0, ...mlDsaIdentifier(oid), 4, 34, 128, 32),
          publicFormat: "spki",
          publicPrefix: Uint8Array.of(48, 130, spkiLength >> 8, spkiLength & 255, ...mlDsaIdentifier(oid), 3, 130, publicKey + 1 >> 8, publicKey + 1 & 255, 0),
          publicLength: publicKey
        };
      }
  }
};
/** @internal */
export const family = {
  module: "Signature",
  specOf,
  privateKeyProto: PrivateKeyProto,
  publicKeyProto: PublicKeyProto,
  isPrivateKey
};
const signParams = algorithm => {
  switch (algorithm._tag) {
    case "Ed25519":
      return {
        name: "Ed25519"
      };
    case "Ecdsa":
      return {
        name: "ECDSA",
        hash: algorithm.hash.name
      };
    case "RsaPss":
      return {
        name: "RSA-PSS",
        saltLength: algorithm.saltLength
      };
    case "RsaPkcs1v15":
      return {
        name: "RSASSA-PKCS1-v1_5"
      };
    case "MlDsa":
      return {
        name: mlDsaName(algorithm)
      };
  }
};
const generateParams = algorithm => {
  switch (algorithm._tag) {
    case "Ed25519":
    case "MlDsa":
      return signParams(algorithm);
    case "Ecdsa":
      return {
        name: "ECDSA",
        namedCurve: algorithm.namedCurve
      };
    case "RsaPss":
    case "RsaPkcs1v15":
      return Asymmetric.rsaGenerateParams(specOf(algorithm), algorithm.modulusLength);
  }
};
// The length of the algorithm's signatures, which for RSA is the size of the
// key's modulus. A signature of another length is rejected without asking
// WebCrypto, so every runtime returns `false` for it.
const signatureLength = (algorithm, cryptoKey) => {
  switch (algorithm._tag) {
    case "Ed25519":
      return 64;
    case "Ecdsa":
      return 2 * Asymmetric.coordinateSizes[algorithm.namedCurve];
    case "RsaPss":
    case "RsaPkcs1v15":
      return Math.ceil(cryptoKey.algorithm.modulusLength / 8);
    case "MlDsa":
      return mlDsaSizes[algorithm.parameterSet].signature;
  }
};
// RFC 8017, section 9.1.1: the encoded message must fit the hash, the salt
// and two more bytes. The modulus is only known once the key is imported, so
// the check throws inside `run`.
const checkSaltLength = (algorithm, cryptoKey) => {
  if (algorithm._tag !== "RsaPss") return;
  let problem;
  if (!Number.isSafeInteger(algorithm.saltLength) || algorithm.saltLength < 0) {
    problem = "PSS salt length must be a non-negative safe integer";
  } else {
    const modulusLength = cryptoKey.algorithm.modulusLength;
    if (algorithm.hash.outputLength + algorithm.saltLength + 2 > Math.ceil((modulusLength - 1) / 8)) {
      problem = `A ${algorithm.saltLength}-byte PSS salt does not fit a ${modulusLength}-bit key with ${algorithm.hash.name}`;
    }
  }
  if (problem !== undefined) throw new internal.Failure(new CryptoError.InvalidArgument({
    description: problem
  }));
};
/**
 * Service that generates key pairs, signs, verifies, and computes public keys.
 *
 * **Example** (Signing and verifying with Ed25519)
 *
 * ```ts import.meta.vitest
 * import { Effect, Layer } from "effect"
 * import { SecureRandom, Signature } from "effect/crypto"
 *
 * const program = Effect.gen(function*() {
 *   const signature = yield* Signature.Signature
 *   const { privateKey, publicKey } = yield* signature.generateKeyPair(Signature.ed25519)
 *   const data = new TextEncoder().encode("message")
 *   const signed = yield* signature.sign(privateKey, data)
 *   return [signed.length, yield* signature.verify(publicKey, signed, data)]
 * })
 *
 * const layer = Signature.layerWebCrypto.pipe(Layer.provide(SecureRandom.layerWebCrypto))
 * await Effect.runPromise(program.pipe(Effect.provide(layer))) // => [64, true]
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class Signature extends /*#__PURE__*/Context.Service()("effect/crypto/Signature") {}
/**
 * Layer that provides `Signature` on the `WebCrypto` reference.
 *
 * **Details**
 *
 * Every algorithm runs on `crypto.subtle`. The layer imports a byte-backed
 * key on first use and caches the `CryptoKey`. Ed25519 and ML-DSA private keys
 * come from `SecureRandom`, so a seeded `SecureRandom` reproduces them.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerWebCrypto = /*#__PURE__*/Layer.effect(Signature, /*#__PURE__*/Effect.gen(function* () {
  const random = yield* SecureRandom.SecureRandom;
  const crypto = yield* WebCrypto.WebCrypto;
  const caches = Asymmetric.makeCaches(family);
  return Signature.of({
    generateKeyPair: algorithm => Asymmetric.generateKeyPair(family, crypto, random, algorithm, generateParams(algorithm)),
    sign: (privateKey, data) => internal.run("Signature", "sign", privateKey.algorithm.name, crypto, async subtle => {
      const cryptoKey = await caches.privateKey(subtle, privateKey);
      checkSaltLength(privateKey.algorithm, cryptoKey);
      return new Uint8Array(await subtle.sign(signParams(privateKey.algorithm), cryptoKey, data));
    }),
    verify: (publicKey, signature, data) => internal.run("Signature", "verify", publicKey.algorithm.name, crypto, async subtle => {
      const cryptoKey = await caches.publicKey(subtle, publicKey);
      checkSaltLength(publicKey.algorithm, cryptoKey);
      if (signature.length !== signatureLength(publicKey.algorithm, cryptoKey)) return false;
      return subtle.verify(signParams(publicKey.algorithm), cryptoKey, signature, data);
    }, cause => Asymmetric.publicKeyError("Signature", "verify", publicKey, cause)),
    publicKeyOf: privateKey => Asymmetric.publicKeyOf(family, crypto, privateKey)
  });
}));
/**
 * Builds an Ed25519 or ML-DSA private key from its 32-byte seed.
 *
 * **Details**
 *
 * The bytes are copied. Another length fails with an `InvalidKey` reason,
 * including the 64-byte Ed25519 `seed‖public key` form libsodium and
 * TweetNaCl use: pass its first 32 bytes. ECDSA and RSA private keys have no
 * raw form, so passing them is a type error.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const privateKey = (algorithm, bytes) => KeyModel.fromBytes("Signature", "privateKey", PrivateKeyProto, algorithm, bytes, algorithm._tag === "MlDsa" ? Asymmetric.checkLength(32, `${mlDsaName(algorithm)} seed`) : Asymmetric.checkSeedLength("Ed25519", "private"));
/**
 * Builds a public key from its raw form: 32 bytes for Ed25519, an
 * uncompressed SEC1 point for ECDSA, or the FIPS 204 encoding for ML-DSA.
 *
 * **Details**
 *
 * The bytes are copied. A wrong length, or a compressed point, fails with an
 * `InvalidKey` reason. Only uncompressed points are taken because Safari and
 * Firefox before 146 reject compressed ones in raw import, though they accept
 * them inside SPKI: decode a compressed point with `KeyFormat.spki`. Whether a
 * point is on the curve is checked when the key is first used. RSA public keys have
 * no raw form, so passing them is a type error.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const publicKey = (algorithm, bytes) => KeyModel.fromBytes("Signature", "publicKey", PublicKeyProto, algorithm, bytes, algorithm._tag === "Ecdsa" ? Asymmetric.checkPoint(algorithm.namedCurve) : algorithm._tag === "MlDsa" ? Asymmetric.checkLength(mlDsaSizes[algorithm.parameterSet].publicKey, `${mlDsaName(algorithm)} public key`) : Asymmetric.checkSeedLength("Ed25519", "public"));
/**
 * Builds a private key from an existing `CryptoKey`, such as a
 * non-extractable one.
 *
 * **Details**
 *
 * The `CryptoKey` must be a private key of the algorithm's WebCrypto name,
 * curve or hash, with the `sign` usage. Otherwise the constructor fails with
 * an `InvalidKey` reason. The modulus length of an RSA algorithm is not
 * checked. The key must come from the `Crypto` object of the `WebCrypto`
 * reference.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const privateKeyFromCryptoKey = (algorithm, cryptoKey) => Asymmetric.fromCryptoKey(family, "privateKeyFromCryptoKey", algorithm, "private", cryptoKey);
/**
 * Builds a public key from an existing `CryptoKey`.
 *
 * **Details**
 *
 * The `CryptoKey` must be a public key of the algorithm's WebCrypto name,
 * curve or hash, with the `verify` usage. Otherwise the constructor fails
 * with an `InvalidKey` reason. The key must come from the `Crypto` object of
 * the `WebCrypto` reference.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const publicKeyFromCryptoKey = (algorithm, cryptoKey) => Asymmetric.fromCryptoKey(family, "publicKeyFromCryptoKey", algorithm, "public", cryptoKey);
/**
 * Exports a key's stored bytes.
 *
 * **Details**
 *
 * Returns a fresh `Uint8Array`: the seed or raw public key for Ed25519 and
 * ML-DSA, PKCS#8 or the uncompressed point for ECDSA, and PKCS#8 or SPKI DER
 * for RSA. A `CryptoKey`-backed key is exported on the `WebCrypto` reference,
 * and fails with a `NotExtractable` reason when the `CryptoKey` is not
 * extractable.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const toBytes = key => Asymmetric.toBytes(family, key);
//# sourceMappingURL=Signature.js.map