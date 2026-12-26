const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");

function readPreset(path) {
    const preset = JSON.parse(readFileSync(path, "utf8").replace(/^\uFEFF/, ""));
    preset.display.metrics.sort();
    return preset;
}

const [fixture, mac, windows] = process.argv.slice(2);
assert.deepEqual(readPreset(mac), readPreset(fixture), "Mac-Windows-Mac preserves the wire fields");
assert.deepEqual(readPreset(windows), readPreset(fixture), "Windows-Mac-Windows preserves the wire fields");
console.log("Portable preset passed both native model round trips.");
