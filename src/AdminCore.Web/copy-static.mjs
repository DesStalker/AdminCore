import { copyFile } from "node:fs/promises";

await Promise.all(["index.html", "app.css"].map(file => copyFile(file, "dist/" + file)));
