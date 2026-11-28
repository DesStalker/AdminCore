import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
const fontRoot = "node_modules/@fontsource-variable/inter";
await mkdir("dist/fonts", { recursive: true });
await Promise.all([
  writeFile("dist/app.css", (await readFile("app.css", "utf8")) + "\n" + (await readFile("admin-editor.css", "utf8"))),
  ...["index.html", "favicon.svg"].map((file) =>
    copyFile(file, "dist/" + file),
  ),
  ...["cyrillic", "latin"].map((set) =>
    copyFile(
      fontRoot + "/files/inter-" + set + "-wght-normal.woff2",
      "dist/fonts/inter-" + set + ".woff2",
    ),
  ),
  copyFile(fontRoot + "/LICENSE", "dist/fonts/Inter-OFL.txt"),
]);
