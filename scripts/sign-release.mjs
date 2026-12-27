// Writes latest.json and latest.json.sig next to the installer (installer/), ready to upload as release assets.
// Installed apps fetch them from GitHub, verify the signature with the public key built into the app, check the
// installer's SHA-256 and size, and only then offer the update.
//
// Usage: node scripts/sign-release.mjs [--version X.Y.Z]
import { createHash, createPrivateKey, sign } from "node:crypto";
import { existsSync, readFileSync, statSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { homedir } from "node:os";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const args = process.argv.slice(2);
const vi = args.indexOf("--version");
const version = vi >= 0
  ? args[vi + 1]
  : readFileSync(join(root, "version.txt"), "utf8").trim();

const keyFile = process.env.SHIPRIGHT_UPDATE_KEY_FILE || join(homedir(), ".shipright-update", "update-signing.key");
const out = join(root, "installer");
const installer = join(out, `ShipRight-Setup-${version}-win-x64.exe`);

if (!existsSync(keyFile)) {
  console.error(`No signing key at ${keyFile}. Run: node scripts/new-update-key.mjs`);
  process.exit(1);
}
if (!existsSync(installer)) {
  console.error(`Installer not found: ${installer}. Build it with iscc.exe shipright.iss first.`);
  process.exit(1);
}

// SHIPRIGHT_UPDATE_URL_BASE is for testing against a local server (the app must then point at the same base).
const urlBase = (process.env.SHIPRIGHT_UPDATE_URL_BASE ||
  `https://github.com/nyingimaina/ShipRight/releases/download/v${version}`).replace(/\/$/, "");

function changelogSection(v) {
  const file = join(root, "docs", "CHANGELOG.md");
  if (!existsSync(file)) return "";
  const m = readFileSync(file, "utf8").replace(/\r\n/g, "\n")
    .match(new RegExp(`^## ${v.replace(/\./g, "\\.")}[^\\n]*\\n([\\s\\S]*?)(?=^## |$(?![\\s\\S]))`, "m"));
  return m ? m[1].trim() : "";
}

const bytes = readFileSync(installer);
const manifest = {
  version,
  notes: changelogSection(version).slice(0, 4000),
  url: `${urlBase}/ShipRight-Setup-${version}-win-x64.exe`,
  sha256: createHash("sha256").update(bytes).digest("hex"),
  size: statSync(installer).size,
};
const json = JSON.stringify(manifest, null, 2) + "\n";
const signature = sign("sha256", Buffer.from(json), {
  key: createPrivateKey(readFileSync(keyFile)),
  dsaEncoding: "ieee-p1363",
}).toString("base64");
writeFileSync(join(out, "latest.json"), json);
writeFileSync(join(out, "latest.json.sig"), signature + "\n");
console.log(`signed ${version}: latest.json + latest.json.sig written to ${out}`);
console.log(`sha256 ${manifest.sha256}`);
