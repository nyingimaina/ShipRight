// Creates the ECDSA P-256 key pair that signs ShipRight update manifests.
// The PRIVATE key is written to your profile (never into the repository) and must be backed up:
// without it you cannot publish updates that installed copies will accept.
// Prints the public key (SPKI DER, base64) to paste into back-end/ShipRight.Server/Modules/Updates/UpdateManifest.cs.
import { generateKeyPairSync } from "node:crypto";
import { existsSync, mkdirSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join } from "node:path";

export const defaultKeyFile = () =>
  process.env.SHIPRIGHT_UPDATE_KEY_FILE || join(homedir(), ".shipright-update", "update-signing.key");

const file = defaultKeyFile();
if (existsSync(file)) {
  console.error(`A signing key already exists at ${file}. Refusing to overwrite it.`);
  process.exit(1);
}

const { publicKey, privateKey } = generateKeyPairSync("ec", { namedCurve: "prime256v1" });
mkdirSync(dirname(file), { recursive: true });
writeFileSync(file, privateKey.export({ type: "pkcs8", format: "pem" }), { mode: 0o600 });
const spki = publicKey.export({ type: "spki", format: "der" }).toString("base64");
console.log(`private key written to ${file}`);
console.log(`PUBLIC_KEY_SPKI_B64 = ${spki}`);
