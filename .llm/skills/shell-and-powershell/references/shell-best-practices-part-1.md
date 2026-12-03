## Overview

Continuation material extracted from `shell-best-practices.md` to keep .llm files within the 300-line budget.

## Solution

## Exit Code Handling

### Understanding Exit Codes

Shell commands communicate success/failure through exit codes:

- `0` = success
- Non-zero = failure (specific codes vary by command)

### Problem: Assuming Success Without Checking

```bash
#!/bin/bash

# BROKEN: No error handling, continues silently on failure
wget https://example.com/file.tar.gz
tar xzf file.tar.gz
cd extracted/
./configure && make && make install
```

If any command fails, subsequent commands may operate on missing/corrupt data.

### Solution: Check Exit Codes Explicitly

```bash
#!/bin/bash
set -e  # Exit on any error

# Or check explicitly:
if ! wget https://example.com/file.tar.gz; then
    echo "Download failed" >&2
    exit 1
fi

# Or use && for command chains:
wget https://example.com/file.tar.gz && \
    tar xzf file.tar.gz && \
    cd extracted/ && \
    ./configure && make && make install
```

## Variable Quoting

### Problem: Unquoted Variables

```bash
#!/bin/bash

file="my file.txt"
rm $file        # BROKEN: Tries to remove "my" and "file.txt" separately
grep $pattern   # BROKEN: Pattern with spaces is split
cd $dir         # BROKEN: Directory with spaces fails
```

### Solution: Always Quote Variables

```bash
#!/bin/bash

file="my file.txt"
rm "$file"        # CORRECT: Removes "my file.txt"
grep "$pattern"   # CORRECT: Pattern preserved
cd "$dir"         # CORRECT: Works with spaces

# Exception: Intentional word splitting (rare, document it)
# shellcheck disable=SC2086
flags="-a -b -c"
cmd $flags  # Intentional: pass as separate arguments
```

## Testing Shell Scripts

### Manual Verification Pattern

```bash
#!/bin/bash

# Test case-sensitivity
echo "Checking file paths..."
for path in scripts/build.sh Scripts/build.sh SCRIPTS/BUILD.SH; do
    if [[ -f "$path" ]]; then
        echo "EXISTS: $path"
    else
        echo "MISSING: $path"
    fi
done

# Test error handling
echo "Testing error scenarios..."
set +e  # Temporarily disable exit-on-error
false && echo "This should not print"
nonexistent_command 2>/dev/null || echo "Command failed as expected"
set -e
```

### ShellCheck Integration

Use [ShellCheck](https://www.shellcheck.net/) to catch common issues:

```bash
# Install
apt-get install shellcheck  # Debian/Ubuntu
brew install shellcheck     # macOS

# Run on scripts
shellcheck scripts/*.sh
shellcheck .husky/*
```

## Check for Matches With Pipefail

`grep -q` can stop reading as soon as it finds a match. With `pipefail`, the producer can receive SIGPIPE and make the pipeline fail even though the text matches.

When the text is already captured, give it to `grep` with a here-string.

```bash
if grep -qE "$pattern" <<< "$text"; then
  echo "Match found."
fi
```

For a Git file list, check the output of a standalone assignment. With `set -e`, a Git error fails the step before it tests the captured text.

```bash
tracked_files="$(git ls-files -- "*.$ext" "**/*.$ext")"
if [[ -n "$tracked_files" ]]; then
  git add --renormalize -- "*.$ext" "**/*.$ext"
fi
```

## See Also

- [PowerShell Best Practices](./powershell-best-practices.md) - Cross-language scripting patterns
- [Git Workflow Robustness](../../github-workflow-consistency/references/git-workflow-robustness.md) - Git command patterns
- [Script and Automation Conventions](../../agent-task-workflow/references/repository-conventions.md#script-and-automation-conventions) - Main context file patterns

## Changelog

| Version | Date       | Changes                                         |
| ------- | ---------- | ----------------------------------------------- |
| 1.1.0   | 2026-01-28 | Added redundant pipe patterns section (PR #150) |
| 1.0.0   | 2026-01-28 | Initial version from PR feedback cycle          |

## Related Links

- [Shell Scripting Best Practices](./shell-best-practices.md)
