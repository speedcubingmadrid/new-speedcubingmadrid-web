// Fails when src/api/schema.gen.ts is not what `npm run gen:api` would write from openapi/v1.json (D-059).
import process from "node:process";
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(fileURLToPath(import.meta.url), "..", "..");
const cli = join(root, "node_modules", "openapi-typescript", "bin", "cli.js");
const committed = join(root, "src", "api", "schema.gen.ts");
const dir = mkdtempSync(join(tmpdir(), "ams-api-"));
try {
  const fresh = join(dir, "schema.gen.ts");
  execFileSync(process.execPath, [cli, "openapi/v1.json", "-o", fresh], {
    cwd: root,
    stdio: "ignore",
  });
  const normalize = (file) => readFileSync(file, "utf8").replace(/\r\n/g, "\n");
  if (normalize(fresh) !== normalize(committed)) {
    console.error(
      "src/api/schema.gen.ts is stale: run `npm run gen:api` in panel/ and commit the result.",
    );
    process.exit(1);
  }
  console.log("src/api/schema.gen.ts is up to date.");
} finally {
  rmSync(dir, { recursive: true, force: true });
}
