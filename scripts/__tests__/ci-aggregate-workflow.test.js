"use strict";
const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const YAML = require("yaml");
const { spawnSync } = require("node:child_process");
const { createHash } = require("node:crypto");
const { walkFiles } = require("../lib/repo-files.js");
const {
  UNITY_LOCK_WINDOWS,
  UNITY_EDITOR_PROFILES,
  UNITY_EDITOR_CONSUMERS,
  DOCS_ONLY_PATH_IGNORES,
  STATIC_CHILD_JOBS,
  STATIC_SCRIPT_INPUTS,
  CORRECTNESS_CATEGORY_FILTERS
} = require("./workflow-test-vectors.json");
const REPO_ROOT = path.resolve(__dirname, "..", "..");
const WORKFLOW_DIR = path.join(REPO_ROOT, ".github", "workflows");
const LOCK_ACTION_PREFIX =
  "Ambiguous-Interactive/ambiguous-organization-build-lock/.github/actions/";
const FORBIDDEN_UNITY_HELPERS =
  /(?:^|[^a-z0-9-])(?:ambiguous-interactive|wallstop)\/unity-helpers(?:[^a-z0-9-]|$)/i;
// Build-lock pins are excluded in .github/dependabot.yml; humans bump them with the docs examples, and each group stays immutably pinned at every call site.
// prettier-ignore
function resolveLockActionPin(actionNames) {
  const shas = new Map(); const comments = new Set(); const label = actionNames.join(", ");
  for (const filePath of [WORKFLOW_DIR, path.join(REPO_ROOT, ".github", "actions")].flatMap((root) => walkFiles(root, { match: (file) => /\.ya?ml$/.test(file) }))) {
    const source = fs.readFileSync(filePath, "utf8");
    for (const name of actionNames) {
      for (const match of source.matchAll(new RegExp(`${escapeRegExp(LOCK_ACTION_PREFIX + name)}@([0-9a-f]{40})([^\\S\\n]+#[^\\n]*)?`, "g"))) {
        shas.set(match[1], [...(shas.get(match[1]) || []), `${path.relative(REPO_ROOT, filePath)}:${name}`]);
        if ((match[2] || "").trim() !== "") comments.add(match[2].trimEnd());
      }
    }
  }
  assert.equal(shas.size, 1, `${label} must share one SHA; found ${JSON.stringify([...shas])}`);
  assert.ok(comments.size <= 1, `${label} version comments disagree: ${[...comments]}`);
  return { sha: [...shas.keys()][0], comment: [...comments][0] || "" };
}
// Acquire/editor/preflight/head-guard share the build lock; return/classify/release/require-confirmed share cleanup policy.
// prettier-ignore
const [LOCK_ACTION_PIN, { sha: CLEANUP_POLICY_SHA }] = [["check-unity-runner-availability", "acquire-build-lock", "release-build-lock", "require-current-pr-head", "ensure-unity-editor"], ["return-unity-license", "classify-unity-cleanup-evidence", "require-confirmed-unity-cleanup"]].map((group) => resolveLockActionPin(group));
const LOCK_ACTION_SHA = LOCK_ACTION_PIN.sha;
// SYNC: workflow-test-vectors.json UNITY_LOCK_WINDOWS mirrors scripts/validate-unity-pr-policy.py LICENSED_LOCK_WINDOWS.
// prettier-ignore
const CONSOLIDATED_WORKFLOWS = ["actionlint.yml", "csharpier-check.yml", "dotnet-tests.yml", "json-format-check.yml", "lint-doc-links.yml", "markdownlint.yml", "script-tests.yml", "spellcheck.yml", "validate-banner.yml", "validate-docs.yml", "validate-llms-txt.yml", "yaml-format-lint.yml"];
// prettier-ignore
const AGGREGATED_JOBS = ["changes", "actionlint", "markdownlint", "csharpier", "dotnet", "docs-dotnet", "runtime-dotnet", "json-format", "line-endings", "spellcheck", "validate-banner", "validate-llms-txt", "yaml-format-lint", "script-tests", "validate-docs", "lint-doc-links"];
const readWorkflow = (file = "ci.yml") => fs.readFileSync(path.join(WORKFLOW_DIR, file), "utf8");
const readWorkflowDocument = (file) => YAML.parseDocument(readWorkflow(file));
function escapeRegExp(value) {
  return value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}
function getJobBlock(source, jobId, sourceName = "ci.yml") {
  const match = new RegExp(`^  ${escapeRegExp(jobId)}:\n`, "m").exec(source);
  assert.ok(match, `${sourceName}:${jobId} job must exist`);
  const rest = source.slice(match.index + match[0].length);
  const nextJob = /^  [A-Za-z0-9_-]+:\n/m.exec(rest);
  return match[0] + rest.slice(0, nextJob?.index);
}
function getStepBlock(jobBlock, stepName) {
  const marker = `      - name: ${stepName}\n`;
  const start = jobBlock.indexOf(marker);
  assert.notEqual(start, -1, `job must include step '${stepName}'`);
  const next = jobBlock.indexOf("\n      - name:", start + marker.length);
  return jobBlock.slice(start, next === -1 ? jobBlock.length : next);
}
function extractShellPatternVariable(source, variableName) {
  const escaped = escapeRegExp(variableName);
  const initialPattern = new RegExp(`^\\s*${escaped}='([^']*)'$`);
  const appendPattern = new RegExp(`^\\s*${escaped}="\\$${escaped}"'([^']*)'$`);
  const pieces = [];
  for (const line of source.split(/\r?\n/)) {
    const match = initialPattern.exec(line) || (pieces.length && appendPattern.exec(line));
    if (match) {
      pieces.push(match[1]);
    } else if (pieces.length) {
      break;
    }
  }
  assert.ok(pieces.length > 0, `ci.yml must build ${variableName}`);
  return pieces.join("");
}
test("active workflows keep the shared safety contract", () => {
  const workflowFiles = fs
    .readdirSync(WORKFLOW_DIR)
    .filter((file) => /\.ya?ml$/.test(file))
    .sort();
  for (const file of workflowFiles) {
    const source = readWorkflow(file);
    const document = readWorkflowDocument(file);
    assert.equal(document.errors.length, 0, `${file} must parse as YAML`);
    // prettier-ignore
    assert.doesNotMatch(source, /npx(?! --no-install markdownlint-cli2(?: |$))[^\n]*markdownlint|markdownlint@/, file);
    // prettier-ignore
    assert.equal(source.match(/npm audit --audit-level=high/g)?.length || 0, source.match(/npx --no-install markdownlint-cli2/g)?.length || 0, file);
    const keys = document.contents.items.map((item) => String(item.key.value));
    assert.deepEqual(
      keys.slice(0, 5),
      ["name", "on", "concurrency", "permissions", "jobs"],
      `${file} must use the canonical top-level key order`
    );
    const workflow = document.toJS();
    assert.equal(Object.hasOwn(workflow.on, "pull_request_target"), false, file);
    assert.equal(
      typeof workflow.concurrency["cancel-in-progress"],
      "boolean",
      `${file} must choose a concurrency cancellation policy`
    );
    assert.equal(typeof workflow.concurrency.group, "string", `${file} must have a group`);
    assert.notEqual(workflow.concurrency.group.trim(), "", `${file} must have a nonempty group`);
    assert.equal(
      typeof workflow.permissions,
      "object",
      `${file} must declare top-level permissions`
    );
    for (const [jobId, job] of Object.entries(workflow.jobs)) {
      const timeout =
        /^Ambiguous-Interactive\/review-tools\/\.github\/workflows\/(openai-review|agent-metrics|dispatch-coordinated-review)\.yml@[0-9a-f]{40}$/.test(
          job.uses
        )
          ? job.with?.["timeout-minutes"]
          : job["timeout-minutes"];
      assert.ok(
        Number.isFinite(timeout) && timeout > 0,
        `${file}:${jobId} must have a positive timeout-minutes`
      );
      for (const step of job.steps || []) {
        if (typeof step.uses === "string" && step.uses.startsWith("actions/checkout@")) {
          assert.equal(
            step.with?.["persist-credentials"],
            false,
            `${file}:${jobId}:${step.name || step.uses} must disable persisted credentials`
          );
        }
      }
    }
  }
});
test("wiki sync deploys every admitted push and fails closed", () => {
  const workflow = readWorkflowDocument("sync-wiki.yml").toJS();
  const filters = workflow.on.push.paths;
  const admitted = (files) =>
    files.some((file) => filters.some((filter) => path.matchesGlob(file, filter)));
  const admittedCases = {
    "docs-only": ["docs/guides/testing.md"],
    "transformer-only": ["scripts/wiki/transform-docs-to-wiki.js"],
    "sidebar-only": ["scripts/wiki/generate_wiki_sidebar.py"],
    "workflow-only": [".github/workflows/sync-wiki.yml"],
    rename: ["docs/old-name.md", "docs/new-name.md"]
  };
  assert.deepEqual(filters, ["docs/**", "scripts/wiki/**", ".github/workflows/sync-wiki.yml"]);
  for (const [name, files] of Object.entries(admittedCases)) {
    assert.equal(admitted(files), true, name);
  }
  assert.equal(admitted(["Runtime/Core/MessageBus.cs"]), false, "unrelated");
  const { validate, sync } = workflow.jobs;
  assert.ok(Object.hasOwn(workflow.on, "workflow_dispatch"), "manual dispatch must remain enabled");
  assert.equal(validate.outputs, undefined, "the divergent deployment detector must stay removed");
  assert.equal(sync.needs, "validate", "validation failures must block deployment");
  assert.equal(sync.if, undefined, "admitted pushes and manual dispatches must always deploy");
  const sidebar = sync.steps.findIndex((step) => step.name === "Generate sidebar");
  assert.ok(sidebar > 0);
  assert.match(sync.steps[sidebar - 1].uses ?? "", /^astral-sh\/setup-uv@[0-9a-f]{40}$/);
  assert.match(sync.steps[sidebar - 1].with?.version ?? "", /^\d+\.\d+\.\d+$/);
  assert.match(sync.steps[sidebar].run, /uv run .* python3 scripts\/wiki\/generate_wiki_sidebar\.py \.\.\/wiki/);
  assert.ok(
    validate.steps.every((step) => step.if === undefined),
    "every admitted run must execute validation"
  );
});
test("opt-in formatting never executes a fork head with repository write permissions", () => {
  const source = readWorkflow("format-on-demand.yml");
  const workflow = readWorkflowDocument("format-on-demand.yml").toJS();
  assert.equal(
    workflow.concurrency.group,
    "${{ github.workflow }}-${{ github.event.issue.number || inputs.pr_number }}"
  );
  assert.equal(workflow.concurrency["cancel-in-progress"], false);
  assert.deepEqual(workflow.permissions, {
    contents: "write",
    issues: "write",
    "pull-requests": "read"
  });
  assert.doesNotMatch(source, /repository:\s*\$\{\{\s*steps\.meta\.outputs\.head_repo/);
  for (const jobId of ["by_comment", "by_dispatch"]) {
    const job = workflow.jobs[jobId];
    const refusal = job.steps.find((step) => step.name === "Refuse fork pull requests");
    const checkouts = job.steps.filter(
      (step) => typeof step.uses === "string" && step.uses.startsWith("actions/checkout@")
    );
    assert.equal(checkouts.length, 1, `${jobId} must have one same-repository checkout`);
    const checkout = checkouts[0];
    assert.equal(refusal.if, "${{ steps.meta.outputs.same_repo != 'true' }}", jobId);
    assert.match(refusal.run, /exit 1/);
    assert.notEqual(refusal["continue-on-error"], true);
    assert.equal(checkout.if, "${{ steps.meta.outputs.same_repo == 'true' }}", jobId);
    assert.equal(checkout.with.repository, undefined, jobId);
  }
  const dispatchMeta = workflow.jobs.by_dispatch.steps.find(
    (step) => step.name === "Resolve PR metadata"
  );
  assert.equal(dispatchMeta.env.PR_NUMBER, "${{ inputs.pr_number }}");
  assert.match(dispatchMeta.with.script, /Number\(process\.env\.PR_NUMBER\)/);
});
test("static CI checks stay consolidated behind CI Success", () => {
  const source = readWorkflow();
  const ciSuccess = getJobBlock(source, "ci-success");
  assert.match(ciSuccess, /\n    name: CI Success\n/);
  assert.match(ciSuccess, /\n    if: \$\{\{ always\(\) \}\}\n/);
  assert.match(ciSuccess, /uses: re-actors\/alls-green@[0-9a-f]{40}/);
  assert.match(ciSuccess, /allowed-skips: ""/);
  assert.match(ciSuccess, /allowed-failures: ""/);
  for (const job of AGGREGATED_JOBS) {
    assert.match(ciSuccess, new RegExp(`\\n      - ${job}\\n`), `CI Success must need ${job}`);
  }
});
test("change detector considers current and previous paths", () => {
  const source = readWorkflow();
  assert.match(
    source,
    /--jq '\.\[\] \| \[\.filename, \(\.previous_filename \/\/ null\)\] \| @json'/
  );
  assert.match(
    source,
    /git diff --name-status --find-renames --diff-filter=(?=[A-Z]*A)(?=[A-Z]*C)(?=[A-Z]*D)(?=[A-Z]*M)(?=[A-Z]*R)(?=[A-Z]*T)[A-Z]+\b/
  );
  assert.match(source, /awk -F '\\t'/);
  assert.match(source, /\$1 ~ \/\^\[RC\]\//);
  assert.match(source, /git fetch --no-tags --depth=1 origin "\$\{before\}"/);
  assert.doesNotMatch(
    source,
    /repos\/\$\{\{ github\.repository \}\}\/compare/,
    "push detection must not use GitHub's compare files list because it is capped"
  );
});
test("change detectors cover harness, package, and changelog contract inputs", () => {
  const source = readWorkflow();
  const scriptsPattern = new RegExp(extractShellPatternVariable(source, "scripts_pattern"));
  // prettier-ignore
  for (const file of ["CHANGELOG.md", "scripts/unity/DxmNUnitResultWriter.cs.txt"]) assert.match(file, new RegExp(/set_output docs_dotnet \\\s*"([^"]+)"/.exec(source)[1]), "Contract inputs must run the documentation and NUnit compatibility tests");
  for (const path of STATIC_SCRIPT_INPUTS) assert.match(path, scriptsPattern);
});
test("static child jobs always report and fail closed on bad change detection", () => {
  const source = readWorkflow();
  for (const [jobId, output] of STATIC_CHILD_JOBS) {
    const jobBlock = getJobBlock(source, jobId);
    assert.match(jobBlock, /\n    needs: changes\n/, `${jobId} must depend on changes`);
    assert.match(jobBlock, /\n    if: \$\{\{ always\(\) \}\}\n/, `${jobId} must always report`);
    const guard = getStepBlock(jobBlock, "Validate change detection");
    assert.match(
      guard,
      new RegExp(
        `\\n        if: \\$\\{\\{ needs\\.changes\\.result != 'success' \\|\\| ` +
          `\\(needs\\.changes\\.outputs\\.${escapeRegExp(output)} != 'true' && ` +
          `needs\\.changes\\.outputs\\.${escapeRegExp(output)} != 'false'\\) \\}\\}\\n`
      ),
      `${jobId} must reject missing or malformed change-detection output`
    );
    assert.match(guard, /\n          exit 1\n/, `${jobId} must fail closed from the guard step`);
    assert.match(
      jobBlock,
      new RegExp(`needs\\.changes\\.outputs\\.${escapeRegExp(output)} == 'false'`),
      `${jobId} must have an explicit skip-success branch`
    );
    assert.match(
      jobBlock,
      new RegExp(`needs\\.changes\\.outputs\\.${escapeRegExp(output)} != 'false'`),
      `${jobId} must gate expensive steps internally`
    );
  }
});
test("committed line endings are gated, not silently repaired", () => {
  const source = readWorkflow();
  const job = getJobBlock(source, "line-endings");
  // Every tracked text file is in scope, so this job is intentionally unfiltered.
  assert.doesNotMatch(job, /\n    needs:/, "line-endings must not be path-filtered");
  // `--renormalize` exposes committed bytes that disagree with .gitattributes.
  const check = getStepBlock(job, "Verify committed bytes match .gitattributes");
  assert.match(check, /git add --renormalize \./);
  assert.match(check, /git diff --cached --quiet/);
  assert.match(check, /\n          exit 1\n/, "drift must fail the job");
  // CSharpier may repair its worktree, but that cannot replace this fail-closed gate.
  const repair = getStepBlock(getJobBlock(source, "csharpier"), "Normalize line endings");
  assert.match(repair, /git reset --hard/);
  assert.doesNotMatch(repair, /exit 1/);
});
test(".gitattributes declares text=auto, never a bare text", () => {
  const source = fs.readFileSync(path.join(REPO_ROOT, ".gitattributes"), "utf8");
  // GitHub-API commits can contain CRLF blobs without applying attributes. A bare
  // `text` then makes a pristine clone appear modified; `text=auto` leaves the
  // blob stable while the line-endings job reports the drift.
  const bare = source
    .split(/\r?\n/)
    .filter((line) => !line.trimStart().startsWith("#"))
    .filter((line) => /^\S+\s+text(\s|$)/.test(line));
  assert.deepEqual(
    bare,
    [],
    `.gitattributes must use 'text=auto', not a bare 'text': ${bare.join("; ")}`
  );
  assert.ok(
    /^\*\s+text=auto\s+eol=lf$/m.test(source),
    ".gitattributes must keep the default '* text=auto eol=lf' rule"
  );
});
test("the stuck-job watchdog never materializes the default branch", () => {
  const source = fs.readFileSync(path.join(WORKFLOW_DIR, "stuck-job-watchdog.yml"), "utf8");
  // Clone the state branch directly. Switching to it from a content-dirty default
  // branch caused 13 consecutive watchdog failures on 2026-07-29.
  const clones = [...source.matchAll(/git(?:_auth)? clone [^\n]*/g)].map((match) =>
    match[0].trim()
  );
  assert.equal(clones.length, 1, `expected exactly one clone; found: ${clones.join(" | ")}`);
  assert.match(
    clones[0],
    /--single-branch --branch "\$\{STATE_BRANCH\}"/,
    "the clone must be scoped to the state branch"
  );
  assert.doesNotMatch(
    source,
    /git checkout -B/,
    "switching between two populated trees is the failure mode being retired"
  );
});
// prettier-ignore
test("source marker scan is tracked-file scoped and cannot self-match workflow text", () => {
  const markerScan = getStepBlock(getJobBlock(readWorkflow(), "line-endings"), "Check source marker policy");
  const included = ["Runtime/**", "Editor/**", "SourceGenerators/**", "Tests/**", "*.cs", "*.csproj", "*.sln"];
  for (const pattern of [/source_pathspecs=\(/, /source_file_count=\$\(git ls-files -- "\$\{source_pathspecs\[@\]\}"/, /Scanning \$\{source_file_count\} tracked source files/, /git grep -n -E -I "\(TODO\|FIXME\)" -- "\$\{source_pathspecs\[@\]\}"/]) assert.match(markerScan, pattern);
  for (const pathspec of included) assert.match(markerScan, new RegExp(`'${escapeRegExp(pathspec)}'`));
  for (const scope of ["--no-ignore", ".github", ".llm"]) assert.doesNotMatch(markerScan, new RegExp(escapeRegExp(scope)));
});
test("script validators run once while script tests stay cross-platform", () => {
  const source = readWorkflow();
  const scriptTests = getJobBlock(source, "script-tests");
  const runScriptTests = getStepBlock(
    scriptTests,
    "Run script tests and Unity editor heartbeat guards"
  );
  const validators = getStepBlock(scriptTests, "Run validators");
  assert.match(
    scriptTests,
    /os:\n          - ubuntu-latest\n          - macos-latest\n          - windows-latest/
  );
  assert.match(getStepBlock(scriptTests, "Setup .NET"), /matrix\.os == 'ubuntu-latest'/);
  assert.match(runScriptTests, /npm run test:all/);
  assert.doesNotMatch(runScriptTests, /node --test scripts\//);
  assert.match(validators, /matrix\.os == 'ubuntu-latest'/);
  assert.match(validators, /\n        run: npm run validate:all\n/);
});
test("issue-template maintenance provisions pinned uv before generation and retry", () => {
  const { steps } = readWorkflowDocument("post-merge-maintenance.yml").toJS().jobs.regenerate;
  const setup = steps.find((step) => /^astral-sh\/setup-uv@/.test(step.uses ?? ""));
  assert.match(setup?.uses ?? "", /^astral-sh\/setup-uv@[0-9a-f]{40}$/);
  assert.match(setup.with?.version ?? "", /^\d+\.\d+\.\d+$/);
  const consumers = steps.filter((step) =>
    /npm run update:issue-template-versions\b/.test(step.run ?? "")
  );
  assert.equal(consumers.length, 2);
  assert.ok(consumers.every((step) => steps.indexOf(setup) < steps.indexOf(step)));
});

test("hosted release generation and repository validation provision pinned uv first", () => {
  const consumers = [
    ["ci.yml", "script-tests", ["validate:all"]],
    ["ci.yml", "validate-banner", ["check:banner"]],
    ["release-prepare.yml", "prepare", ["sync:banner", "update:issue-template-versions", "validate:all"]],
    ["release.yml", "validate", ["validate:all"]]
  ];
  for (const [filename, job, commands] of consumers) {
    const { steps } = readWorkflowDocument(filename).toJS().jobs[job];
    const installs = steps.filter((step) => /^astral-sh\/setup-uv@/.test(step.uses ?? ""));
    assert.equal(installs.length, 1, job);
    const [install] = installs;
    assert.match(install.uses, /^astral-sh\/setup-uv@[0-9a-f]{40}$/, job);
    assert.match(install.with?.version ?? "", /^\d+\.\d+\.\d+$/, job);
    for (const command of commands) {
      const consumer = steps.find((step) =>
        (step.run ?? "").split("\n").some((line) => line.trim() === `npm run ${command}`)
      );
      assert.ok(consumer, `${job} uses ${command}`);
      assert.ok(steps.indexOf(install) < steps.indexOf(consumer), `${job} installs uv before ${command}`);
      assert.equal(install.if, consumer.if, job);
    }
  }
});
test("standalone static-check workflows are not reintroduced", () => {
  for (const workflow of CONSOLIDATED_WORKFLOWS) {
    assert.equal(
      fs.existsSync(path.join(WORKFLOW_DIR, workflow)),
      false,
      `${workflow} is consolidated into ci.yml; do not restore it as a separate required gate`
    );
  }
});
test("copyable build-lock documentation follows the runner and App credential contract", () => {
  for (const relativePath of [
    "docs/ops/ci-and-github-settings.md",
    "docs/ops/ambiguous-release-migration.md"
  ]) {
    const source = fs.readFileSync(path.join(REPO_ROOT, relativePath), "utf8");
    const acquireExample = new RegExp(
      `uses: ${escapeRegExp(LOCK_ACTION_PREFIX)}acquire-build-lock@${LOCK_ACTION_SHA}${escapeRegExp(LOCK_ACTION_PIN.comment)}[\\s\\S]*?\`\`\``
    ).exec(source);
    assert.ok(acquireExample, `${relativePath} must contain a copyable acquire example`);
    for (const binding of [
      /require-resource-lifecycle: "true"\n\s+minimum-release-cooldown-seconds: "0"\n\s+[\s\S]*runner-id: \$\{\{ runner\.name \}\}/,
      /github-token: \$\{\{ github\.token \}\}/,
      /pull-request-number: \$\{\{ github\.event\.pull_request\.number \}\}/,
      /expected-head-sha: \$\{\{ github\.event\.pull_request\.head\.sha \}\}/,
      /BUILD_LOCK_APP_ID: \$\{\{ secrets\.BUILD_LOCK_APP_ID \}\}/,
      /BUILD_LOCK_APP_PRIVATE_KEY: \$\{\{ secrets\.BUILD_LOCK_APP_PRIVATE_KEY \}\}/
    ]) {
      assert.match(acquireExample[0], binding, relativePath);
    }
    assert.match(source, /`BUILD_LOCK_APP_ID`/, `${relativePath} must list the App ID secret`);
    assert.match(
      source,
      /`BUILD_LOCK_APP_PRIVATE_KEY`/,
      `${relativePath} must list the App key secret`
    );
  }
});
test("dependabot never splits a build-lock bump from the copyable docs examples", () => {
  const updates = YAML.parse(
    fs.readFileSync(path.join(REPO_ROOT, ".github", "dependabot.yml"), "utf8")
  ).updates;
  const ignore = (updates.find((u) => u["package-ecosystem"] === "github-actions") || {}).ignore;
  assert.ok(Array.isArray(ignore), "dependabot.yml github-actions block must carry an ignore list");
  const patterns = ignore.map((entry) => entry["dependency-name"] || "");
  // prettier-ignore
  const actions = ["acquire-build-lock", "check-unity-runner-availability", "release-build-lock", "require-current-pr-head", "return-unity-license", "classify-unity-cleanup-evidence", "require-confirmed-unity-cleanup"];
  for (const name of actions) {
    const dependency = `${LOCK_ACTION_PREFIX}${name}`;
    const matched = patterns.some((pattern) =>
      new RegExp(`^${escapeRegExp(pattern).replaceAll("\\*", ".*")}$`).test(dependency)
    );
    assert.ok(
      matched,
      `dependabot.yml must ignore ${dependency}; its pin is copied into docs/ops and automation cannot edit both files in one commit`
    );
  }
});
// prettier-ignore
test("dependabot selects the uv updater for the uv-generated Python locks", () => { const updates = YAML.parse(fs.readFileSync(path.join(REPO_ROOT, ".github", "dependabot.yml"), "utf8")).updates; const rootUvUpdates = updates.filter((update) => update["package-ecosystem"] === "uv" && update.directory === "/"); const rootPipUpdates = updates.filter((update) => update["package-ecosystem"] === "pip" && update.directory === "/"); assert.equal(rootUvUpdates.length, 1, "dependabot.yml must define one root uv update entry"); assert.equal(rootPipUpdates.length, 0, "uv-generated locks must not use the pip updater, which recompiles with pip-compile"); assert.deepEqual(rootUvUpdates[0].groups?.["python-locks-all"]?.patterns, ["*"]); });
test("every Unity lock window releases with explicit cleanup proof", () => {
  const acquire = `uses: ${LOCK_ACTION_PREFIX}acquire-build-lock@${LOCK_ACTION_SHA}${LOCK_ACTION_PIN.comment}`;
  const returnLicense = `uses: ${LOCK_ACTION_PREFIX}return-unity-license@${CLEANUP_POLICY_SHA}`;
  const classify = `uses: ${LOCK_ACTION_PREFIX}classify-unity-cleanup-evidence@${CLEANUP_POLICY_SHA}`;
  const release = `uses: ${LOCK_ACTION_PREFIX}release-build-lock@${LOCK_ACTION_SHA}${LOCK_ACTION_PIN.comment}`;
  const gate = `uses: ${LOCK_ACTION_PREFIX}require-confirmed-unity-cleanup@${CLEANUP_POLICY_SHA}`;
  const runnerLabels = new Map([
    ["perf-numbers.yml", '[["self-hosted","Windows","RAM-64GB","fast"]]'],
    ["release.yml", '[["self-hosted","Windows","RAM-64GB"]]'],
    ["runner-bootstrap.yml", '[["self-hosted","Windows","RAM-64GB"]]'],
    ["unity-benchmarks.yml", '[["self-hosted","Windows","RAM-64GB"]]'],
    ["unity-tests.yml", '[["self-hosted","Windows","RAM-64GB"]]']
  ]);
  const preflightAction = `${LOCK_ACTION_PREFIX}check-unity-runner-availability@${LOCK_ACTION_SHA}${LOCK_ACTION_PIN.comment}`;
  const workflowSources = fs
    .readdirSync(WORKFLOW_DIR)
    .filter((file) => /\.ya?ml$/.test(file))
    .map(readWorkflow);

  for (const [file, labels] of runnerLabels) {
    const preflight = getJobBlock(readWorkflow(file), "runner-preflight", file);
    const contracts = [
      /\n    name: Self-hosted runner registration preflight\n/,
      /\n    runs-on: ubuntu-latest\n/,
      new RegExp(`uses: ${escapeRegExp(preflightAction)}`),
      /reader-app-id: \$\{\{ secrets\.BUILD_LOCK_READER_APP_ID \}\}/,
      /reader-app-private-key: \$\{\{ secrets\.BUILD_LOCK_READER_APP_PRIVATE_KEY \}\}/,
      new RegExp(`required-label-sets: '${escapeRegExp(labels)}'`)
    ];
    for (const contract of contracts) assert.match(preflight, contract, file);
    assert.doesNotMatch(preflight, /RUNNER_AUDIT_PAT|Soft pass|soft-pass|Require an online/i, file);
    if (file === "runner-bootstrap.yml")
      assert.doesNotMatch(preflight, /\n        run:|\.status|\$\{\{ inputs\.runner-label/);
  }
  for (const source of workflowSources) {
    assert.doesNotMatch(source, /\b(?:DAD|ELI)-MACHINE\b/i);
  }
  const correctnessJob = getJobBlock(readWorkflow("unity-tests.yml"), "unity-tests", "unity-tests.yml");
  const inspectCache = getStepBlock(correctnessJob, "Inspect retained correctness project caches");
  assert.match(inspectCache, /github\.event_name == 'workflow_dispatch' && !inputs\.consumer_install_validation/);
  const runnerAudit = readWorkflow("runner-bootstrap.yml");
  const packageAudit = getJobBlock(runnerAudit, "package-log-capture", "runner-bootstrap.yml");
  const retainedPackageLogs = getStepBlock(packageAudit, "Capture retained Unity Package Manager diagnostics");
  assert.match(retainedPackageLogs, /DXM_REQUESTED_RUNNER: \$\{\{ inputs\.runner-label \}\}/);
  const runnerAuditJob = getJobBlock(runnerAudit, "bootstrap", "runner-bootstrap.yml");
  assert.match(runnerAudit, /^name: Runner Audit \(Windows\)$/m);
  assert.doesNotMatch(runnerAudit, /^\s+detect-only:$/m);
  assert.match(runnerAuditJob, /\n\s+DetectOnly = \$true\n/);
  assert.match(runnerAuditJob, /Join-Path \$env:RUNNER_TOOL_CACHE 'u6-v3'/);
  assert.doesNotMatch(runnerAuditJob, /\binputs\.detect-only\b/);
  const pilotJob = getJobBlock(runnerAudit, "pilot-contract-smoke", "runner-bootstrap.yml");
  const pilotMode = getStepBlock(pilotJob, "Validate isolated pilot mode");
  assert.match(pilotJob, /runs-on: >-\n[\s\S]*?toJSON\(inputs\.runner-label\)/);
  assert.match(pilotMode, /License recovery cannot launch a player/);
  assert.match(pilotMode, /DXM_REQUESTED_RUNNER: \$\{\{ inputs\.runner-label \}\}/);
  assert.match(pilotMode, /if \(\$modes\[3\] -and \(\[string\]::IsNullOrWhiteSpace\(\$env:DXM_REQUESTED_RUNNER\) -or \$env:DXM_REQUESTED_RUNNER -ine \$env:RUNNER_NAME\)\)/);
  assert.ok(pilotJob.indexOf(pilotMode) < pilotJob.indexOf("id: acquire_lock"));
  for (const name of ["Resolve pinned performance CPU profile", "Require MSVC C++ toolchain"]) {
    assert.match(getStepBlock(pilotJob, name), /if: \$\{\{ !inputs\['perf-license-recovery'\] \}\}/);
  }
  // prettier-ignore
  const hostPrereqAction = fs.readFileSync(path.join(WORKFLOW_DIR, "..", "actions", "assert-unity-host-prereqs", "action.yml"), "utf8");
  assert.doesNotMatch(hostPrereqAction, /^\s+auto-install:$/m);
  assert.match(hostPrereqAction, /& \$scriptPath -DetectOnly/);
  assert.doesNotMatch(hostPrereqAction, /& \$scriptPath\s*$/m);
  for (const action of [acquire, returnLicense, classify, release, gate]) {
    const count = workflowSources.reduce((sum, source) => sum + source.split(action).length - 1, 0);
    assert.equal(count, UNITY_LOCK_WINDOWS.length, action);
  }
  // Every Unity step must use the editor-path output from the central validation gate.
  const editorPathBinding = "${{ steps.ensure_unity_editor.outputs.editor-path }}";

  for (const [file, jobId, licensedWorkName, emptyAware, jobTimeout] of UNITY_LOCK_WINDOWS) {
    const label = `${file}:${jobId}`;
    const licensedCondition = `${file === "perf-numbers.yml" ? "success\\(\\) && " : ""}${file === "unity-tests.yml" ? "!cancelled\\(\\) && " : ""}${emptyAware ? "steps\\.compute\\.outputs\\.is-empty != 'true' && " : ""}steps\\.acquire_lock\\.outputs\\.acquired == 'true'${["pilot-contract-smoke", "native-sdk-floor"].includes(jobId) ? " && !inputs\\['perf-license-recovery'\\]" : ""}`;
    const job = getJobBlock(readWorkflow(file), jobId, file);
    const install = getStepBlock(job, "Install artifact tooling dependencies");
    assert.match(
      install,
      /id: install_dependencies\n[\s\S]*shell: pwsh\n[\s\S]*\bnpm ci [^\n]*--ignore-scripts --no-audit --no-fund\n/
    );
    assert.doesNotMatch(install, /continue-on-error:|\n        if:/);
    assert.ok(
      job.indexOf("id: setup_node") < job.indexOf(install) &&
        job.indexOf(install) < job.indexOf(acquire),
      `${label}: install before acquiring a license`
    );
    for (const step of YAML.parse(job)[jobId].steps.filter(
      (step) => step.uses === "./.github/actions/redact-unity-artifacts"
    )) {
      assert.match(
        step.if,
        /steps\.install_dependencies\.outcome == 'success'/,
        `${label}: failed installs cannot authorize redaction or uploads`
      );
    }
    // prettier-ignore
    assert.match(job, new RegExp(`\\n    timeout-minutes: ${jobTimeout ?? (file === "unity-tests.yml" ? 1140 : 900)}\\n`), `${label}: lifecycle budget`);
    if (["perf-numbers.yml", "unity-benchmarks.yml", "unity-tests.yml"].includes(file) && jobId !== "process-cold") {
      assert.match(job, /\n      fail-fast: false\n      max-parallel: 1\n/, `${label} fairness`);
    }
    for (const action of [acquire, returnLicense, classify, release, gate]) {
      assert.equal(job.split(action).length - 1, 1, `${label}: ${action}`);
    }

    // prettier-ignore
    const lifecycleNames = ["Require manually installed Unity editor", "Validate Unity license secrets", "Acquire organization Unity lock", "Require acquired Unity lock", licensedWorkName, "Return Unity license", "Classify Unity cleanup evidence", "Release organization Unity lock", "Require confirmed Unity cleanup"];
    const positions = lifecycleNames.map((name) => job.indexOf(`      - name: ${name}`));
    const sortedPositions = [...positions].sort((a, b) => a - b);
    assert.ok(
      positions.every((position) => position >= 0),
      `${label} lifecycle steps must all exist`
    );
    assert.deepEqual(positions, sortedPositions, `${label} lifecycle order`);

    // prettier-ignore
    const [validationStep, credentialStep, acquireStep, requireStep, workStep, returnStep, classifyStep, releaseStep, gateStep] = lifecycleNames.map((name) => getStepBlock(job, name));

    // The central immutable gate validates the runner-owned editor before any
    // credential reference or checkout, stays success-dependent and
    // failure-propagating, and refuses provisioning.
    // prettier-ignore
    const contracts = [
      [validationStep, /\n        id: ensure_unity_editor\n/],
      [validationStep, /\n        timeout-minutes: 10\n/],
      [validationStep, new RegExp(`uses: ${escapeRegExp(LOCK_ACTION_PREFIX)}ensure-unity-editor@${LOCK_ACTION_SHA}([\\s\\n]|#)`)],
      [validationStep, /install-root: \$\{\{ runner\.tool_cache \}\}\\u6-v3\n/, `${label}: the gate must pin the trusted editor root`],
      [validationStep, /diagnostics-path: unity-editor-check\.json\n/, `${label}: the gate must write its diagnostics contract path`],
      [validationStep, /ci-managed-only: true\n[\s\S]*require-healthy-existing: true\n/, `${label}: the gate must refuse fallback installs`],
      [validationStep, new RegExp(`provisioning-profile: ${escapeRegExp(jobId === "process-cold" ? "StandaloneWindowsIl2Cpp" : UNITY_EDITOR_PROFILES[file])}\\n`), `${label}: the gate must use the reviewed provisioning profile`],
      [credentialStep, /uses: \.\/\.github\/actions\/validate-unity-license/],
      [acquireStep, /\n        id: acquire_lock\n/],
      [acquireStep, /\n          require-resource-lifecycle: "true"\n          minimum-release-cooldown-seconds: "0"\n/, `${label}: require central lifecycle configuration and accept its cooldown`],
      [requireStep, /\n        if: \$\{\{ steps\.acquire_lock\.outputs\.acquired != 'true' \}\}\n[\s\S]*\n        run: exit 1\n/],
      [workStep, new RegExp(`\\n        if: \\$\\{\\{ ${licensedCondition} \\}\\}\\n`), label],
      [workStep, /-LicenseReturnOwner Central/, `${label}: the trusted central action must own the post-activation return`],
      [returnStep, /\n        id: return_unity_license\n        if: \$\{\{ always\(\) && steps\.acquire_lock\.outputs\.acquired == 'true' \}\}\n/],
      [classifyStep, /\n        id: cleanup_classification\n        if: \$\{\{ always\(\) && steps\.acquire_lock\.outputs\.acquired == 'true' \}\}\n/],
      [classifyStep, /return-log-digest: \$\{\{ steps\.return_unity_license\.outputs\.return-log-digest \}\}/],
      [releaseStep, /\n        id: release_unity_lock\n        if: always\(\)\n        timeout-minutes: 5\n/],
      [releaseStep, /resource-cleanup-status: \$\{\{ steps\.cleanup_classification\.outputs\.resource-cleanup-status \}\}/],
      [gateStep, /\n        if: always\(\)\n        timeout-minutes: 2\n/],
      [gateStep, /classification-complete: \$\{\{ steps\.cleanup_classification\.outputs\.classification-complete \}\}/],
      [gateStep, /release-outcome: \$\{\{ steps\.release_unity_lock\.outcome \}\}/],
      ...(["perf-numbers.yml", "unity-benchmarks.yml", "unity-tests.yml"].includes(file) || jobId === "unity-checks" ? [[workStep, /-UnityInstallRoot \(Join-Path \$env:RUNNER_TOOL_CACHE 'u6-v3'\)/, `${label}: licensed work and central return must use the same trusted editor root`]] : [])
    ];
    for (const [actual, contract, message] of contracts) assert.match(actual, contract, message);

    assert.doesNotMatch(
      validationStep,
      /\n        if:/,
      `${label}: the editor gate must keep GitHub's implicit success chain`
    );
    assert.doesNotMatch(
      validationStep,
      /\n        continue-on-error:/,
      `${label}: the editor gate must propagate failure`
    );
    assert.doesNotMatch(returnStep, /continue-on-error:/);

    // prettier-ignore
    if (file === "unity-tests.yml" && jobId !== "process-cold") { assert.match(readWorkflow(file), /consumer_install_validation:\n\s+description:.*\n\s+type: boolean\n\s+default: false/); for (const fragment of [/-VerifyConsumerInstalls/, /!inputs\.consumer_install_validation && steps\.compute_playmode/, /!inputs\.consumer_install_validation && steps\.compute_standalone/, /CONSUMER_INSTALL_VALIDATION: \$\{\{ inputs\.consumer_install_validation \}\}/]) assert.match(job, fragment, `${label}: consumer installs must remain manual-only and replace ordinary modes`); }
    const parsedSteps = YAML.parse(job)[jobId].steps;
    const gateIndex = parsedSteps.findIndex((step) => step.id === "ensure_unity_editor");
    assert.ok(gateIndex >= 0, `${label}: editor gate step must exist`);
    // prettier-ignore
    assert.ok(parsedSteps.slice(0, gateIndex).every((s) => /require-current-pr-head@/.test(s.uses || "") && s["timeout-minutes"] <= 2) && gateIndex <= 1 && parsedSteps.at(-1).name === "Require confirmed Unity cleanup", `${label}: bounded head guard and terminal cleanup gate`);
    const consumers = UNITY_EDITOR_CONSUMERS.find(
      ([candidateFile, candidateJobId]) => candidateFile === file && candidateJobId === jobId
    );
    assert.ok(consumers, `${label}: the contract must declare its Unity-consuming steps`);
    for (const consumerId of consumers[2]) {
      const consumerIndex = parsedSteps.findIndex((step) => step.id === consumerId);
      assert.ok(consumerIndex > gateIndex, `${label}:${consumerId} must follow the editor gate`);
      assert.equal(
        parsedSteps[consumerIndex].env.UNITY_EDITOR_PATH,
        editorPathBinding,
        `${label}:${consumerId} must run the editor the gate validated`
      );
    }

    const acquireHolder = /holder-id-suffix: (.+)\n/.exec(acquireStep);
    const releaseHolder = /holder-id-suffix: (.+)\n/.exec(releaseStep);
    const acquireRunner = /runner-id: (.+)\n/.exec(acquireStep);
    const releaseRunner = /runner-id: (.+)\n/.exec(releaseStep);
    // prettier-ignore
    for (const [identity, name] of [[acquireHolder, "acquire holder"], [releaseHolder, "release holder"], [acquireRunner, "acquire runner"], [releaseRunner, "release runner"]]) assert.ok(identity, `${label} ${name} identity`);
    assert.equal(releaseHolder?.[1], acquireHolder?.[1], `${label} holder identity`);
    assert.equal(releaseRunner?.[1], acquireRunner?.[1], `${label} runner identity`);

    assert.doesNotMatch(
      job,
      /\n    environment:/,
      `${label} must not require environment approval`
    );
    assert.doesNotMatch(job, /Delete private Unity cleanup evidence/, label);
  }
});
test("Unity scripts retain bounded return-at-start evidence", () => {
  const sources = [
    path.join("scripts", "unity", "run-ci-tests.ps1"),
    path.join("scripts", "unity", "export-unitypackage.ps1")
  ].map((file) => fs.readFileSync(path.join(REPO_ROOT, file), "utf8"));
  const source = sources.join("\n");

  assert.equal((source.match(/unity-return-preflight-/g) || []).length, 2);
  assert.equal((source.match(/Remove-Item -LiteralPath \$returnLogPath -Force/g) || []).length, 2);
  assert.equal(
    (source.match(/Add-Content -LiteralPath \$LogPath -Value "exit_return_rc=\$exitCode"/g) || [])
      .length,
    2
  );
  assert.doesNotMatch(
    fs.readFileSync(path.join(REPO_ROOT, "package.json"), "utf8"),
    /validate:unity-license-classifiers/
  );
});
test("Unity CI defers every post-activation return to the central action", () => {
  for (const file of ["run-ci-tests.ps1", "export-unitypackage.ps1"]) {
    const source = fs.readFileSync(path.join(REPO_ROOT, "scripts", "unity", file), "utf8");
    assert.match(source, /\[ValidateSet\('Local', 'Central'\)\]/, file);
    assert.match(source, /\[string\]\$LicenseReturnOwner = 'Local'/, file);
    assert.match(
      source,
      /if \(\$hasLicenseCreds -and \$LicenseReturnOwner -eq 'Local'\) \{\s+Invoke-UnityLicenseReturn/,
      file
    );
  }
});

// The behavioral classifier, malformed-record and matrix cases run in test_validate_unity_pr_policy.py.
// Keep only the cross-workflow invariants here; performance has no automatic PR lane.
// prettier-ignore
test("documentation-only PRs retain the centrally enrolled Unity skip contract", () => {
  const unity = readWorkflowDocument("unity-tests.yml").toJS(), gate = readWorkflowDocument("unity-docs-gate.yml").toJS();
  assert.deepEqual(unity.on.pull_request["paths-ignore"], DOCS_ONLY_PATH_IGNORES);
  assert.deepEqual(gate.on.pull_request.paths, [".github/workflows/**", ...DOCS_ONLY_PATH_IGNORES]);
  assert.equal(gate.jobs.report.if, "${{ always() }}");
  assert.equal(gate.jobs.report.name, "${{ (needs.classify.result != 'success' || needs.classify.outputs.documentation_only != 'false') && 'Unity CI Success' || 'Unity docs gate not applicable' }}");
  assert.deepEqual(gate.jobs.report.needs, ["classify"]);
  const source = readWorkflow("unity-tests.yml");
  for (const id of ["runner-preflight", "unity-tests"]) {
    const job = getJobBlock(source, id, "unity-tests.yml");
    assert.match(job, /github\.event\.pull_request\.user\.login != 'dependabot\[bot\]'/);
    assert.doesNotMatch(job, /github\.actor != 'dependabot\[bot\]'/);
  }
  assert.match(getStepBlock(getJobBlock(source, "unity-tests", "unity-tests.yml"), "Upload shipping-fidelity artifacts"), /always\(\) &&[\s\S]*!cancelled\(\) &&[\s\S]*steps\.acquire_lock\.outputs\.acquired == 'true'[\s\S]*if-no-files-found: error/);
});

// prettier-ignore
test("devcontainer classification covers image inputs and fails safe on incomplete listings", (t) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-devcontainer-filter-")); t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const workflow = readWorkflowDocument("devcontainer-test.yml").toJS(), step = workflow.jobs.changes.steps[0];
  const bash = process.platform === "win32" ? path.join(process.env.ProgramFiles, "Git", "bin", "bash.exe") : "bash";
  const classify = (records, count = "1", event = "pull_request", ghStatus = 0) => {
    const output = path.join(root, "output"); fs.writeFileSync(output, "");
    const result = spawnSync(bash, ["-c", 'gh() { printf "%s\\n" "$RECORDS"; return "$GH_STATUS"; };\n' + step.run], {
      env: { ...process.env, EVENT_NAME: event, EXPECTED_FILE_COUNT: count, PR_NUMBER: "1", GITHUB_REPOSITORY: "test/repo", RECORDS: records, GH_STATUS: String(ghStatus), GITHUB_OUTPUT: output }
    });
    return { status: result.status, stderr: result.stderr, output: fs.readFileSync(output, "utf8").trim() };
  };
  assert.equal(step.env.EXPECTED_FILE_COUNT, "${{ github.event.pull_request.changed_files }}");
  for (const [name, files, relevant] of [
    ["Dockerfile", [".devcontainer/Dockerfile"], true], ["workflow", [".github/workflows/ci.yml"], false],
    ["action", [".github/actions/install-pinned-lychee/action.yml"], false], ["image dependency", ["package.json"], true],
    ["SDK build input", ["global.json"], true], ["build context", [".dockerignore"], true], ["dependency lock", ["package-lock.json"], true],
    ["unrelated script suite", ["scripts/__tests__/llm-harness.test.js"], false], ["tool script", ["scripts/llm/harness.js"], false],
    ["image workflow", [".github/workflows/devcontainer-test.yml"], true], ["smoke dependency", ["scripts/unity/lib/asmdef-discovery.js"], true],
    ["docs SDK", [".docs-tests/global.json"], true], ["issue template", [".github/ISSUE_TEMPLATE/bug_report.yml"], false],
    ["docs", ["docs/index.md"], false], ["runtime", ["Runtime/Core/MessageBus.cs"], false], ["rename out", ["docs/example.txt", ".devcontainer/old.sh"], true]
  ]) {
    const result = classify(JSON.stringify(files)); assert.equal(result.status, 0, String(result.stderr)); assert.equal(result.output, `relevant=${relevant}`, name);
    assert.equal(files.some((file) => workflow.on.push.paths.some((glob) => path.matchesGlob(file, glob))), relevant, `push: ${name}`);
  }
  for (const [name, records, count, event, status] of [
    ["empty", "", "1", "pull_request", 0], ["truncated", '["docs/a.md"]', "2", "pull_request", 0], ["malformed", "bad", "1", "pull_request", 0],
    ["missing count", '["docs/a.md"]', "", "pull_request", 0], ["API failure", '["docs/a.md"]', "1", "pull_request", 1], ["manual", "", "", "workflow_dispatch", 0]
  ]) {
    const result = classify(records, count, event, status); assert.ok(result.status !== 0 || result.output === "relevant=true", name);
  }
});
// prettier-ignore
test("Unity CI Success aggregates enforce the closed trusted-skip result shape", () => {
  const bash = process.platform === "win32" ? path.join(process.env.ProgramFiles, "Git", "bin", "bash.exe") : "bash";
  for (const [file, aggregateId, preflightJob, licensedJob] of [
    ["unity-tests.yml", "unity-ci-success", "runner-preflight", "unity-tests"],
    ["perf-numbers.yml", "perf-unity-success", "runner-preflight", "perf-benchmarks"]
  ]) {
    const job = readWorkflowDocument(file).toJS().jobs[aggregateId];
    assert.ok(
      String(job.if) === "always()" || String(job.if) === "${{ always() }}",
      `${file}: the aggregate must be exactly always()`
    );
    assert.equal(job.steps.length, 1, `${file}: the trusted-skip shape keeps exactly one gate step`);
    const gate = job.steps[0];
    assert.equal(gate.shell, "bash");
    assert.equal(gate["continue-on-error"], undefined);
    assert.deepEqual(Object.keys(gate.env), file === "unity-tests.yml" ? ["RUNNER_PREFLIGHT_RESULT", "UNITY_TESTS_RESULT", "PROCESS_COLD_RESULT", "FORK_PR", "DEPENDABOT_PR"] : ["RUNNER_PREFLIGHT_RESULT", "UNITY_TESTS_RESULT", "FORK_PR", "DEPENDABOT_PR"]);
    assert.equal(gate.env.RUNNER_PREFLIGHT_RESULT, `\${{ needs.${preflightJob}.result }}`);
    assert.equal(gate.env.UNITY_TESTS_RESULT, `\${{ needs.${licensedJob}.result }}`);
    if (file === "unity-tests.yml") assert.equal(gate.env.PROCESS_COLD_RESULT, "${{ needs.process-cold.result }}");
    assert.equal(gate.env.FORK_PR, "${{ github.event_name == 'pull_request' && github.event.pull_request.head.repo.full_name != github.repository }}");
    assert.equal(gate.env.DEPENDABOT_PR, "${{ github.event_name == 'pull_request' && github.event.pull_request.user.login == 'dependabot[bot]' }}");
    // Execute the exact committed gate script against its truth table: the
    // two untrusted pull-request shapes skip green, every trusted run needs
    // both jobs green, and any other result shape fails.
    const run = (env) => spawnSync(bash, ["-c", gate.run], { env: { ...process.env, ...env } }).status;
    const truthTable = [
      ["fork pull requests skip green", { FORK_PR: "true", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "skipped", UNITY_TESTS_RESULT: "skipped", PROCESS_COLD_RESULT: "skipped" }, 0],
      ["dependabot pull requests skip green", { FORK_PR: "false", DEPENDABOT_PR: "true", RUNNER_PREFLIGHT_RESULT: "skipped", UNITY_TESTS_RESULT: "skipped", PROCESS_COLD_RESULT: "skipped" }, 0],
      ["trusted runs need all jobs green", { FORK_PR: "false", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "success", UNITY_TESTS_RESULT: "success", PROCESS_COLD_RESULT: "success" }, 0],
      ["a skipped licensed job on a trusted run is red", { FORK_PR: "false", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "skipped", UNITY_TESTS_RESULT: "skipped", PROCESS_COLD_RESULT: "skipped" }, 1],
      ["a partial trusted run is red", { FORK_PR: "false", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "success", UNITY_TESTS_RESULT: "skipped", PROCESS_COLD_RESULT: "success" }, 1],
      ["a skipped process-cold job on a trusted run is red", { FORK_PR: "false", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "success", UNITY_TESTS_RESULT: "success", PROCESS_COLD_RESULT: "skipped" }, 1],
      ["a failed licensed job is red", { FORK_PR: "false", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "success", UNITY_TESTS_RESULT: "failure", PROCESS_COLD_RESULT: "success" }, 1],
      ["a failed process-cold job is red", { FORK_PR: "false", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "success", UNITY_TESTS_RESULT: "success", PROCESS_COLD_RESULT: "failure" }, 1],
      ["a fork run that executed licensed work is red", { FORK_PR: "true", DEPENDABOT_PR: "false", RUNNER_PREFLIGHT_RESULT: "success", UNITY_TESTS_RESULT: "success", PROCESS_COLD_RESULT: "success" }, 1]
    ];
    for (const [name, env, expected] of truthTable.filter(([name]) => file === "unity-tests.yml" || !name.includes("process-cold"))) {
      assert.equal(run(env), expected, `${file}: ${name}`);
    }
  }
  const unityJob = readWorkflowDocument("unity-tests.yml").toJS().jobs["unity-ci-success"];
  assert.deepEqual(unityJob.permissions, { actions: "read" });
  assert.equal(readWorkflowDocument("unity-tests.yml").toJS().jobs["unity-tests"].name, "Unity ${{ matrix.unity-version }} all modes");
});
// prettier-ignore
test("active automation rejects direct Unity Helpers dependencies and pins external actions", () => {
  for (const [name, source, forbidden] of [["canonical owner", "uses: Ambiguous-Interactive/unity-helpers/action@ref", true], ["former owner case-insensitively", "uses: WALLSTOP/UNITY-HELPERS/action@ref", true], ["YAML comment", "# uses: Ambiguous-Interactive/unity-helpers/action@ref\nuses: ./local", false], ["different owner", "uses: notambiguous-interactive/unity-helpers/action@ref", false], ["different repository", "uses: wallstop/unity-helpers-fork/action@ref", false]]) assert.equal(FORBIDDEN_UNITY_HELPERS.test(JSON.stringify(YAML.parse(source))), forbidden, name);
  for (const filePath of [WORKFLOW_DIR, path.join(REPO_ROOT, ".github", "actions")].flatMap((root) => walkFiles(root, { match: (file) => /\.ya?ml$/.test(file) }))) {
    const source = fs.readFileSync(filePath, "utf8");
    assert.doesNotMatch(JSON.stringify(YAML.parse(source)), FORBIDDEN_UNITY_HELPERS, `${path.relative(REPO_ROOT, filePath)} must not directly depend on Unity Helpers`);
    for (const match of source.matchAll(/^\s*uses:\s+([^\s#]+)(?:\s+#.*)?$/gm)) { const action = match[1]; if (!action.startsWith("./") && !action.startsWith("docker://")) assert.match(action, /@[0-9a-f]{40}$/, `${path.relative(REPO_ROOT, filePath)}: ${action} must be immutable`); }
  }
  const files = [...new Set(UNITY_LOCK_WINDOWS.map(([file]) => file))];
  for (const file of files) {
    const source = fs.readFileSync(path.join(WORKFLOW_DIR, file), "utf8");
    const credentialPattern = /secrets\.(?:UNITY_(?:SERIAL|EMAIL|PASSWORD)|BUILD_LOCK_APP_(?:ID|PRIVATE_KEY))/g;
    const sourceCredentialCount = [...source.matchAll(credentialPattern)].length;
    const jobs = UNITY_LOCK_WINDOWS.filter(([candidate]) => candidate === file).map(([, jobId]) => getJobBlock(source, jobId, file));
    const licensedCredentialCount = jobs.reduce((count, job) => count + [...job.matchAll(credentialPattern)].length, 0);
    assert.equal(sourceCredentialCount, licensedCredentialCount, `${file}: credentials must be scoped to protected licensed jobs`);
  }
  for (const [file, jobId] of UNITY_LOCK_WINDOWS.filter(([file]) => ["perf-numbers.yml", "unity-tests.yml"].includes(file))) {
    const source = fs.readFileSync(path.join(WORKFLOW_DIR, file), "utf8");
    if (file === "perf-numbers.yml") { const steps = YAML.parse(source).jobs["perf-benchmarks"].steps; const honesty = fs.readFileSync(path.join(REPO_ROOT, "Tests/Runtime/Comparisons/ComparisonAllocationHonestyTests.cs"), "utf8"); const atoms = fs.readFileSync(path.join(REPO_ROOT, "Tests/Runtime/Comparisons/UnityAtoms/UnityAtomsComparisonContractTests.cs"), "utf8"); const payloadAbi = fs.readFileSync(path.join(REPO_ROOT, "Tests/Runtime/Comparisons/PayloadAbiBenchmarkContractTests.cs"), "utf8"); assert.doesNotMatch(source, /\n  pull_request:/, file); assert.doesNotMatch(source, /\n  comment-perf-doc:/, file); assert.doesNotMatch(source, /id: run_contracts|perf-contracts|comparison-contracts/); assert.equal(steps.find((step) => step.id === "run_tests").env.DXM_UNITY_TEST_CATEGORY, "${{ matrix.benchmark-suite == 'internal' && 'PerfBench' || 'PerfComparison;ComparisonContract' }}"); assert.equal(steps.find((step) => step.id === "run_allocation_contracts").env.DXM_UNITY_TEST_CATEGORY, "ComparisonAllocationContract"); assert.match(honesty, /\[Category\("ComparisonAllocationContract"\), Category\("Allocation"\)\]/); assert.doesNotMatch(honesty, /Category\("ComparisonContract"\)/); assert.doesNotMatch(atoms, /\[Category\("ComparisonContract"\)\]\s*public sealed class/); assert.match(atoms, /\[Category\("ComparisonAllocationContract"\)\]\s*\[Category\("Allocation"\)\]\s*public void StructDispatchAllocatesLessThanOneObjectPerEmit/); assert.match(payloadAbi, /\[Category\("ComparisonContract"\)\]\s*public sealed class PayloadAbiBenchmarkContractTests/); assert.doesNotMatch(payloadAbi, /\[Category\("PerfBench"\)\]\s*public sealed class PayloadAbiBenchmarkContractTests/); }
    else assert.match(getJobBlock(source, jobId, file), /github\.event_name != 'pull_request'/, `${file}:${jobId}`);
  }
});
test("release workflows pin App write scopes and denied-push diagnostics", () => {
  const release = fs.readFileSync(path.join(WORKFLOW_DIR, "release.yml"), "utf8");
  const prepare = fs.readFileSync(path.join(WORKFLOW_DIR, "release-prepare.yml"), "utf8");
  const tag = fs.readFileSync(path.join(WORKFLOW_DIR, "release-tag.yml"), "utf8");
  // prettier-ignore
  for (const [name, source, pattern] of [
    ["prepare App scopes", getStepBlock(getJobBlock(prepare, "prepare"), "Generate the auto-commit GitHub App token"), /permission-contents: write[\s\S]*permission-pull-requests: write/],
    ["prepare fatal formatting", getStepBlock(getJobBlock(prepare, "prepare"), "Validate the prepared tree"), /^(?![\s\S]*\n        continue-on-error:)(?:(?!\n          set \+e\n)[\s\S])*\n          set -euo pipefail\n(?:(?!\n          set \+e\n)[\s\S])*\n          npm run format:check\n/],
    ["prepare validation before publishing", getJobBlock(prepare, "prepare"), /^(?:(?!\n      - name: Push|\b(?:git\s+[^\n]*\bpush|push origin|gh pr create)\b)[\s\S])*- name: Validate the prepared tree[\s\S]*- name: Push the release branch and open the PR[\s\S]*\n          recovery_dir="artifacts\/release-prepare"\n[\s\S]*git format-patch -1 --stdout/],
    ["prepare diagnostics", prepare, /- name: Push the release branch and open the PR[\s\S]*release branch push failure[\s\S]*has Contents: write[\s\S]*ruleset or branch rule[\s\S]*recovery patch was written/],
    ["prepare recovery upload", prepare, /- name: Upload failed release preparation patch[\s\S]*\n          path: artifacts\/release-prepare\/\n          if-no-files-found: ignore\n/],
    ["tag App scope", tag, /- name: Generate the auto-commit GitHub App token[\s\S]*\n          permission-contents: write\n/],
    ["tag diagnostics", tag, /- name: Create and push the annotated release tag[\s\S]*\n          push_status=\$\{PIPESTATUS\[0\]\}\n[\s\S]*release tag push failure[\s\S]*Manual fallback:/]
  ]) assert.match(source, pattern, name);
  assert.match(
    getStepBlock(getJobBlock(release, "verify-tag"), "Verify semver tag matches package.json"),
    /if \[ "\$\{GITHUB_REF_TYPE\}" != "tag" \]; then[\s\S]*exit 1/
  );
  assert.doesNotMatch(prepare, /\.artifacts\/release-prepare/);
});
for (const [mode, expected] of Object.entries(CORRECTNESS_CATEGORY_FILTERS)) {
  test(`${mode} correctness category filter retains lifecycle coverage and excludes heavy work`, () => {
    const steps = YAML.parse(readWorkflow("unity-tests.yml")).jobs["unity-tests"].steps;
    const step = steps.find((candidate) => candidate.id === `run_${mode}`);
    assert.ok(step, `${mode} correctness step must exist`);
    assert.match(step.run, new RegExp(`-TestMode ${mode}\\b`));
    assert.deepEqual(step.env.DXM_UNITY_TEST_CATEGORY.split(";").sort(), expected.toSorted());
  });
}
/** Check the actual release pack step against single and ambiguous archive output. */
// prettier-ignore
test("release pack step hashes one actual archive and rejects ambiguous output", () => {
  const bash = process.platform === "win32" ? path.join(process.env.ProgramFiles, "Git", "bin", "bash.exe") : "bash";
  const step = Object.values(YAML.parse(fs.readFileSync(path.join(WORKFLOW_DIR, "release.yml"), "utf8")).jobs).flatMap((job) => job.steps ?? []).find((candidate) => candidate.name === "Pack npm package");
  for (const ambiguous of [false, true]) {
    const temp = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-release-pack-"));
    try {
      fs.writeFileSync(path.join(temp, "package.json"), JSON.stringify({ name: "com.wallstop-studios.dxmessaging", version: "0.0.0" }));
      fs.mkdirSync(path.join(temp, ".artifacts/release"), { recursive: true });
      const stale = path.join(temp, ".artifacts/release/stale.tgz"); if (ambiguous) fs.writeFileSync(stale, "retained");
      fs.mkdirSync(path.join(temp, "bin")); fs.writeFileSync(path.join(temp, "bin", "sha256sum"), "#!/bin/sh\nexit 89\n"); fs.chmodSync(path.join(temp, "bin", "sha256sum"), 0o755);
      const output = path.join(temp, "output.txt"); const result = spawnSync(bash, ["-c", 'export PATH="$PWD/bin:$PATH";\n' + step.run], { cwd: temp, encoding: "utf8", env: { ...process.env, GITHUB_OUTPUT: output } });
      if (ambiguous) { assert.notEqual(result.status, 0, "An existing second archive must fail qualification"); assert.equal(fs.readFileSync(stale, "utf8"), "retained"); }
      else { assert.equal(result.status, 0, `${result.stdout}\n${result.stderr}`); assert.match(fs.readFileSync(output, "utf8"), /^package-file=com.wallstop-studios.dxmessaging-0.0.0\.tgz\r?\n$/); const archive = path.join(temp, ".artifacts/release/com.wallstop-studios.dxmessaging-0.0.0.tgz"); const digest = createHash("sha256").update(fs.readFileSync(archive)).digest("hex"); assert.equal(fs.readFileSync(archive + ".sha256", "utf8"), `${digest}  ${path.basename(archive)}\n`); }
    } finally { fs.rmSync(temp, { recursive: true, force: true }); }
  }
});
/** Check both actual smoke command blocks against valid and invalid documentation SDK versions. */
// prettier-ignore
test("container SDK smoke checks accept allowed docs feature bands", { skip: process.platform === "win32" }, () => {
  const workflow = YAML.parse(readWorkflow("devcontainer-test.yml"));
  for (const job of ["test", "test-arm64"]) {
    const command = workflow.jobs[job].steps.find((step) => step.with?.runCmd).with.runCmd;
    const start = command.indexOf("expected_sdk="); const end = command.indexOf('echo "=== .NET 10 SDK + runtime presence ==="');
    assert.ok(0 <= start && start < end, `${job}: retain the real SDK-resolution block`);
    const block = command.slice(start, end); const temp = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-sdk-smoke-"));
    try {
      for (const directory of ["bin", "SourceGenerators", ".net-tests", ".docs-tests"]) fs.mkdirSync(path.join(temp, directory));
      for (const relative of ["global.json", ".docs-tests/global.json"]) fs.copyFileSync(path.join(REPO_ROOT, relative), path.join(temp, relative));
      const dotnet = path.join(temp, "bin", "dotnet"); fs.writeFileSync(dotnet, '#!/usr/bin/env bash\nif [[ "$PWD" == */.docs-tests ]]; then printf "%s\\n" "$DXM_DOCS_SDK"; else printf "10.0.404\\n"; fi\n'); fs.chmodSync(dotnet, 0o755);
      for (const [version, accepted] of [["10.0.100", true], ["10.0.404", true], ["10.0.500", true], ["10.0.99", false], ["10.1.100", false], ["9.0.999", false], ["11.0.100", false], ["10.0.500-preview", false]]) {
        const result = spawnSync("bash", ["-euo", "pipefail", "-c", block], { cwd: temp, encoding: "utf8", env: { ...process.env, PATH: `${path.join(temp, "bin")}${path.delimiter}${process.env.PATH}`, DXM_DOCS_SDK: version } });
        assert.equal(result.status === 0, accepted, `${job}/${version}: ${result.stdout}\n${result.stderr}`);
      }
    } finally { fs.rmSync(temp, { recursive: true, force: true }); }
  }
});

// Run the production detector with recorded paths, including rename endpoints.
// prettier-ignore
test("managed suites follow their inputs and retain both validation tiers", (t) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "dxm-managed-filter-")); t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const workflow = readWorkflowDocument("ci.yml").toJS(), step = workflow.jobs.changes.steps[1];
  const bash = process.platform === "win32" ? path.join(process.env.ProgramFiles, "Git", "bin", "bash.exe") : "bash";
  const run = step.run.replaceAll("${{ github.event_name }}", "pull_request").replaceAll("${{ github.repository }}", "test/repo").replaceAll("${{ github.event.pull_request.number }}", "1");
  for (const [file, expected] of [
    ["docs/architecture/performance.md", [false, false, false, false]], ["docs/guides/testing.md", [false, true, false, false]],
    ["SourceGenerators/Generator.cs", [true, true, true, false]], ["Runtime/Core/MessageBus/MessageBus.cs", [false, true, true, true]],
    ["Tests/Runtime/MemoryReclaim/DisabledTokenRetentionTests.cs", [false, false, true, true]], ["Tests/Runtime/Core/MessageRecorderTests.cs", [false, false, true, false]],
    ["Editor/Analyzers/BaseCallIlInspector.cs", [true, true, true, false]], ["Editor/Analyzers/BaseCallLogMessageParser.cs", [true, true, false, false]],
    ["Editor/Analyzers/BaseCallReportAggregator.cs", [true, true, false, false]], ["Editor/Analyzers/BaseCallTypeScannerCore.cs", [true, true, false, false]],
    ["Editor/Analyzers/DxMessagingConsoleHarvester.cs", [false, true, false, false]], ["scripts/mcp/DxMcpTestRunner.cs.txt", [false, true, false, false]],
    ["Runtime/Core/Helper/MessageCache.cs", [false, true, true, true]], [".github/workflows/ci.yml", [true, true, true, true]]
  ]) {
    const output = path.join(root, "output"); fs.writeFileSync(output, "");
    const result = spawnSync(bash, ["-c", 'gh() { printf "%s\\n" "$CHANGED_FILE"; };\n' + run], { encoding: "utf8", env: { ...process.env, CHANGED_FILE: JSON.stringify([file, null]), EXPECTED_FILE_COUNT: "1", GITHUB_OUTPUT: output } });
    assert.equal(result.status, 0, result.stderr);
    const outputs = Object.fromEntries(fs.readFileSync(output, "utf8").trim().split("\n").map((line) => line.split("=")));
    assert.deepEqual(["dotnet", "docs_dotnet", "runtime_dotnet", "managed_exhaustive"].map((key) => outputs[key]), expected.map(String), file);
  }
  for (const [record, count] of [["", "1"], ["bad", "1"], ['["docs/a.md",null]', "2"], ['["docs/a.md",null]', ""], ['[null,null]', "1"]]) {
    const output = path.join(root, "output"); fs.writeFileSync(output, "");
    const result = spawnSync(bash, ["-c", 'gh() { printf "%s\\n" "$CHANGED_FILE"; };\n' + run], { encoding: "utf8", env: { ...process.env, CHANGED_FILE: record, EXPECTED_FILE_COUNT: count, GITHUB_OUTPUT: output } });
    assert.equal(result.status, 0, result.stderr); assert.ok(fs.readFileSync(output, "utf8").trim().split("\n").every((line) => line.endsWith("=true")), `uncertain listing: ${record}`);
  }
  assert.ok(workflow.on.schedule.length > 0);
  const runtime = workflow.jobs["runtime-dotnet"], commands = runtime.steps.filter((step) => step.run).map((step) => step.run).join("\n");
  for (const pattern of [/TestCategory!=Exhaustive/, /TestCategory=Exhaustive/, /--logger "trx;LogFileName=fast.trx"/, /--logger "trx;LogFileName=exhaustive.trx"/]) assert.match(commands, pattern);
  assert.match(runtime.steps.find((step) => step.name.startsWith("Run exhaustive")).if, /managed_exhaustive/);
  assert.equal((commands.match(/RunConfiguration.TreatNoTestsAsError=true/g) || []).length, 3);
  assert.equal(runtime.steps.find((step) => step.with?.name === "managed-runtime-results").with["if-no-files-found"], "error");
});
