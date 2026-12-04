"use strict";

const releaseVectors = require("./release-changelog-vectors.json");

// Release publication and unit coverage for the shared changelog-section extractor
// (scripts/release/changelog.js) that release.yml, release-prepare.yml, and
// release-drafter.yml all consume. Guards the v3.1.0 regression class: the
// published GitHub Release body must be the matching `## [version]` CHANGELOG
// section, never a stub. Fenced-code-block awareness is the subtle invariant a
// plain `awk '/^## \[/'` scan gets wrong.

const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
const YAML = require("yaml");

const { extractSection } = require("../release/changelog.js");

// Execute the shipped shell; only GitHub transport is replaced by a local fixture.
const RELEASE_API_STUB = `
const fs = require('node:fs');
const path = require('node:path');
const args = process.argv.slice(2);
const state = JSON.parse(fs.readFileSync('state.json', 'utf8'));
state.calls.push(args);
const fail = (message) => { console.error(message); process.exitCode = 1; };
const output = (value) => process.stdout.write(JSON.stringify(value));
const endpoint = args.find((arg) => arg.startsWith('repos/')) || '';
if (args[0] === 'api' && endpoint.includes('?per_page=')) {
  if (state.failure === 'lookup' || !args.includes('--paginate') || !args.includes('--slurp')) { output([[]]); fail('incomplete lookup'); }
  else output([[{tag_name:'v0.0.1'}], state.release ? [state.release] : []]);
} else if (args[0] === 'api' && endpoint.endsWith('/releases/7')) output(state.release);
else if (args[0] === 'api' && endpoint.includes('/assets/')) {
  const asset = state.release.assets.find((asset) => asset.id === Number(endpoint.split('/').pop()));
  if (state.failure === 'download') fail('download failed');
  else process.stdout.write(asset.content);
} else if (args[0] === 'release' && args[1] === 'create') {
  if (!args.includes('--draft') || !args.includes('--verify-tag')) fail('unsafe create');
  else state.release = {id:7, tag_name:'v1.2.3', draft:true, assets:[]};
} else if (args[0] === 'release' && args[1] === 'upload') {
  if (state.release.draft !== true) fail('published assets overwritten');
  else if (state.failure === 'upload') fail('upload failed');
  else state.release.assets = args.slice(3).filter((arg) => !arg.startsWith('--')).map((file, i) =>
    ({id:i+1, name:path.basename(file), state:'uploaded', content:fs.readFileSync(file, 'utf8')}));
} else if (args[0] === 'release' && args[1] === 'edit') state.release.draft = false;
else fail('unexpected command: ' + JSON.stringify(args));
fs.writeFileSync('state.json', JSON.stringify(state));
`;

for (const scenario of [
  "new",
  "draft",
  "published",
  "immutable",
  "lookup",
  "upload",
  "download",
  "invalid-draft",
  "invalid-id",
  ...[0, 1, 2, 3].flatMap((index) => [`missing-${index}`, `corrupt-${index}`, `duplicate-${index}`])
]) {
  test(`release publication verifies bytes before publishing: ${scenario}`, (t) => {
    if (process.platform === "win32") return t.skip("Release publication runs on Ubuntu");
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-release-publish-"));
    try {
      const names = [
        "package.tgz",
        "package.tgz.sha256",
        "package.unitypackage",
        "package.unitypackage.sha256"
      ];
      const assets = names.map((name, index) => ({
        id: index + 1,
        name,
        state: "uploaded",
        content: `bytes-${index}\n`
      }));
      for (const asset of assets) fs.writeFileSync(path.join(root, asset.name), asset.content);
      const state = {
        calls: [],
        failure: scenario,
        release: { tag_name: "v1.2.3", draft: false, immutable: scenario === "immutable", assets }
      };
      state.release.id = scenario === "invalid-id" ? null : 7;
      if (scenario === "new") state.release = null;
      if (scenario === "draft" || scenario === "upload") state.release.draft = true;
      if (scenario === "invalid-draft") state.release.draft = "false";
      const [defect, index] = scenario.split("-");
      if (defect === "missing") assets.splice(Number(index), 1);
      if (defect === "corrupt") assets[Number(index)].content += "corruption";
      if (defect === "duplicate") assets.push({ ...assets[Number(index)], id: 99 });
      fs.writeFileSync(path.join(root, "state.json"), JSON.stringify(state));
      fs.writeFileSync(path.join(root, "github.cjs"), RELEASE_API_STUB);
      const workflow = YAML.parse(
        fs.readFileSync(path.join(__dirname, "../../.github/workflows/release.yml"), "utf8")
      );
      const steps = workflow.jobs.publish.steps;
      const step = steps.find((step) => step.name === "Create or update GitHub Release");
      assert.ok(steps.findIndex((item) => item.run?.includes("npm publish")) < steps.indexOf(step));
      const result = spawnSync(
        "bash",
        ["-c", 'gh() { "$RELEASE_TEST_NODE" github.cjs "$@"; }\n' + step.run],
        {
          cwd: root,
          encoding: "utf8",
          env: {
            ...process.env,
            RELEASE_TEST_NODE: process.execPath,
            GITHUB_REPOSITORY: "test/repo",
            RELEASE_TAG: "v1.2.3",
            ...Object.fromEntries(
              ["PACKAGE_FILE", "CHECKSUM_FILE", "UNITYPACKAGE_FILE", "UNITYPACKAGE_CHECKSUM"].map(
                (key, index) => [key, names[index]]
              )
            )
          }
        }
      );
      const finalState = JSON.parse(fs.readFileSync(path.join(root, "state.json"), "utf8"));
      const success = ["new", "draft", "published", "immutable"].includes(scenario);
      assert.equal(result.status === 0, success, `${scenario}: ${result.stdout}\n${result.stderr}`);
      const edits = finalState.calls.filter((call) => call[1] === "edit");
      assert.equal(edits.length, success ? 1 : 0, "failed verification must not publish or edit");
      if (success) {
        assert.equal(finalState.release.draft, false);
        assert.equal(
          finalState.calls.filter((call) => call.some((arg) => arg.includes("/assets/"))).length,
          4
        );
        assert.equal(finalState.calls.at(-1)[1], "edit", "all downloads precede publication");
      }
      if (!["new", "draft", "upload"].includes(scenario)) {
        assert.ok(
          !finalState.calls.some((call) => ["create", "upload"].includes(call[1])),
          "published reruns and failed lookups must not write assets"
        );
      }
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });
}

const SAMPLE = releaseVectors.sectionSample.join("\n");

test("extractSection returns the trimmed body under the matching heading", () => {
  const section = extractSection(SAMPLE, "3.1.0");
  assert.match(section, /^### Added/);
  assert.match(section, /Real feature for 3\.1\.0\./);
  // Stops at the next real `## [` heading: the 3.0.1 body must not leak in.
  assert.doesNotMatch(section, /oldest documented change/);
  // No leading/trailing blank lines.
  assert.equal(section, section.trim());
});

test("a `## [x]` line inside a fenced code block is not a section boundary", () => {
  // The fenced `## [9.9.9]` lives INSIDE the 3.1.0 section; a fence-blind scan
  // would truncate the section there. It must be retained verbatim instead.
  const section = extractSection(SAMPLE, "3.1.0");
  assert.match(section, /## \[9\.9\.9\]/);
  assert.match(section, /A fix whose example embeds a fake heading/);
  // And `9.9.9` is not itself an extractable section (it is only fenced text).
  assert.throws(() => extractSection(SAMPLE, "9.9.9"), /9\.9\.9/);
});

test("a fenced `## [x]` with an info string is still not a boundary", () => {
  // CommonMark fences carry info strings (` ```ts {1,2} `, ` ```c-sharp `). A
  // `\w*`-only fence regex misses those and truncates the section at the inner
  // `## ` line; the section body must survive intact past such a fence.
  const content = releaseVectors.sectionWithInfoFence.join("\n");
  const section = extractSection(content, "5.0.0");
  assert.match(section, /tail after the fence/);
  assert.doesNotMatch(section, /older/);
});

test("a section with only `### ` subsection headers (no entries) throws", () => {
  // Symmetric with prepare-release's hasContent guard: header-only is not
  // publishable release notes.
  const content = releaseVectors.sectionWithoutEntries.join("\n");
  assert.throws(() => extractSection(content, "6.0.0"), /no content/);
});

test("the last section reads to end-of-file", () => {
  const section = extractSection(SAMPLE, "3.0.1");
  assert.match(section, /The oldest documented change\./);
  assert.equal(section, section.trim());
});

test("Unreleased is extractable by name", () => {
  const section = extractSection(SAMPLE, "Unreleased");
  assert.match(section, /Unreleased entry one\./);
  assert.doesNotMatch(section, /Real feature for 3\.1\.0/);
});

test("a missing version throws naming the version", () => {
  assert.throws(() => extractSection(SAMPLE, "2.0.0"), /2\.0\.0/);
});

test("CRLF input is normalized before extraction", () => {
  const crlf = SAMPLE.replace(/\n/g, "\r\n");
  assert.equal(extractSection(crlf, "3.0.1"), extractSection(SAMPLE, "3.0.1"));
});

test("the unbracketed `## X.Y.Z` heading form is also matched", () => {
  // verify-tag in release.yml accepts `## [x]` OR `## x`; the extractor must
  // agree so a release that passes the gate can always render its notes.
  const unbracketed = ["# Changelog", "", "## 4.2.0", "", "- Plain heading entry.", ""].join("\n");
  assert.match(extractSection(unbracketed, "4.2.0"), /Plain heading entry\./);
});

// --- release-notes.js CLI: section + optional install footer ----------------

const RELEASE_NOTES_CLI = path.join(__dirname, "..", "release", "release-notes.js");

for (const mode of ["stdout", "footer-file", "missing-version"]) {
  test(`release-notes.js CLI: ${mode}`, () => {
    // A temporary changelog keeps these cases independent of released versions.
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-notes-"));
    try {
      const changelog = path.join(dir, "CHANGELOG.md");
      const out = path.join(dir, "notes.md");
      fs.writeFileSync(changelog, SAMPLE, "utf8");
      const version = mode === "missing-version" ? "0.0.1" : "3.1.0";
      const args = [RELEASE_NOTES_CLI, "--version", version, "--changelog", changelog];
      if (mode === "footer-file") args.push("--footer", "--out", out);
      const result = spawnSync(process.execPath, args, { encoding: "utf8" });
      assert.equal(result.status === 0, mode !== "missing-version", `${mode}: ${result.stderr}`);
      if (mode === "missing-version") return;
      const notes = mode === "footer-file" ? fs.readFileSync(out, "utf8") : result.stdout;
      assert.match(notes, /Real feature for 3\.1\.0\./, mode);
      assert.doesNotMatch(notes, /oldest documented change/, mode);
      if (mode === "footer-file") {
        assert.match(notes, /com\.wallstop-studios\.dxmessaging@3\.1\.0/, mode);
        assert.match(notes, /## Install/, mode);
      }
    } finally {
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });
}

test("release admission requires renderable changelog notes", (t) => {
  if (process.platform === "win32") return t.skip("Release admission runs on Ubuntu");
  function readStep(file, job, id) {
    const workflow = YAML.parse(fs.readFileSync(path.join(__dirname, "../../.github/workflows", file), "utf8"));
    return workflow.jobs[job].steps.find((step) => step.id === id).run;
  }
  const detect = readStep("release-tag.yml", "detect", "detect");
  const verify = readStep("release.yml", "verify-tag", "verify");
  const accepted = "proceed=true\nversion=4.0.0\ntag=v4.0.0\n";
  const noOp = "proceed=false\n";
  const releaseSubject = "release: v4.0.0";
  const validNotes = "## [4.0.0]\n\n- Real release entry.\n";
  const bareNotes = "## 4.0.0\n\n- Real release entry.\n";
  const fencedNotes = "## [Unreleased]\n\n```markdown\n## [4.0.0]\nexample only\n```\n";
  const wrongVersion = "## [4.0.1]\n\n- Different release.\n";
  const cases = [
    ["bracketed", validNotes, releaseSubject, false, 0, accepted, 0],
    ["bare", bareNotes, releaseSubject, false, 1, "", 0],
    ["fenced", fencedNotes, releaseSubject, false, 1, "", 1],
    ["empty", "## [4.0.0]\n\n### Fixed\n", releaseSubject, false, 1, "", 1],
    ["wrong version", wrongVersion, releaseSubject, false, 1, "", 1],
    ["fenced bracket and valid bare", fencedNotes + bareNotes, releaseSubject, false, 1, "", 0],
    ["bare heading before bracketed", "## 4.0.0\n" + validNotes, releaseSubject, false, 1, "", 1],
    ["already tagged", fencedNotes, releaseSubject, true, 0, noOp, 1],
    ["ordinary push", wrongVersion, "Ordinary work", false, 0, noOp, 1],
    ["wrong subject", validNotes, "Wrong release title", false, 1, "", 0]
  ];
  for (const [label, changelog, subject, tagExists, detectStatus, detectOutput, verifyStatus] of cases) {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-release-admission-"));
    try {
      fs.symlinkSync(path.resolve(__dirname, ".."), path.join(root, "scripts"), "dir");
      fs.writeFileSync(path.join(root, "package.json"), '{"version":"4.0.0"}\n');
      fs.writeFileSync(path.join(root, "CHANGELOG.md"), changelog);
      const git = spawnSync("bash", ["-e", "-c", 'git init -q && git -c user.name=Fixture -c user.email=test@example.invalid commit --allow-empty -qm "$1"', "--", subject], {
        cwd: root,
        encoding: "utf8"
      });
      assert.equal(git.status, 0, git.stderr);
      const outputPath = path.join(root, "output");
      for (const [run, expectedStatus, expectedOutput] of [
        [detect, detectStatus, detectOutput],
        [verify, verifyStatus, verifyStatus === 0 ? "package-version=4.0.0\ntag=v4.0.0\n" : ""]
      ]) {
        fs.writeFileSync(outputPath, "");
        const result = spawnSync("bash", ["-c", 'gh() { [[ "$*" == "api repos/test/repo/git/ref/tags/v4.0.0" && "$TAG_EXISTS" == true ]]; }\n' + run], {
          cwd: root,
          encoding: "utf8",
          env: {
            ...process.env,
            GITHUB_OUTPUT: outputPath,
            GITHUB_REPOSITORY: "test/repo",
            GITHUB_REF_TYPE: "tag",
            GITHUB_REF_NAME: "v4.0.0",
            TAG_EXISTS: String(tagExists)
          }
        });
        assert.equal(result.status, expectedStatus, `${label}: ${result.stdout}\n${result.stderr}`);
        assert.equal(fs.readFileSync(outputPath, "utf8"), expectedOutput, label);
      }
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  }
});
