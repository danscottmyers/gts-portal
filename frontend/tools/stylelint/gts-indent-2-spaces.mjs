/**
 * Local stylelint plugin: gts/indent-2-spaces.
 *
 * Enforces the Task 14 "indentation 2" requirement for the ads stylesheet.
 * Core stylelint dropped its formatting rules in v16 (they moved to
 * stylelint-config-stylistic, which the Ashley Artifactory npm feed does
 * not carry — package 404s, verified 2026-11-18), so the check lives here
 * instead of being dropped: every syntax node's indentation must be a
 * multiple of 2 spaces, never a tab.
 *
 * Walks the postcss AST rather than raw lines, so comment continuation
 * text (the file header's 3-space comment style) and multiline value
 * continuations are not false positives. Reported at the node's own start
 * offset — the first non-whitespace character of the line it begins.
 *
 * Two known gaps, accepted and recorded in the decision log (2026-11-18):
 *   1. CLOSING braces are not judged — postcss hangs `}` on the enclosing
 *      block node, whose source start is the OPENING line, so a
 *      mis-indented `   }` is invisible to this rule.
 *   2. The primary option is truth-tested only — any truthy value acts as
 *      `true` and is not validated against the boolean schema (an
 *      array/object form is silently honored as "on"), any falsy value
 *      disables the rule, and secondary options are never read.
 */

import stylelint from 'stylelint';

const ruleName = 'gts/indent-2-spaces';

const messages = stylelint.utils.ruleMessages(ruleName, {
  tab: 'Indentation must use spaces, not tabs (the ads stylesheet is two-space indented).',
  odd: (found) => `Indentation must be a multiple of 2 spaces (found ${found}).`,
});

const plugin = stylelint.createPlugin(ruleName, (primary) => (root, result) => {
  if (!primary) return;

  const lines = root.source.input.css.split('\n');

  root.walk((node) => {
    // Comments carry their own style (the header's continuation text);
    // they are not syntax indentation.
    if (node.type === 'comment') return;

    const { line, column } = node.source.start;
    const leading = /^[ \t]*/.exec(lines[line - 1])[0];
    const width = column - 1; // postcss columns are 1-based
    if (width === 0) return;

    // The node may start mid-line (e.g. a block that follows another on
    // the same line) — only judge pure line starts.
    if (leading.length < width) return;

    // utils.report's index/endIndex are RELATIVE to the node's own source,
    // so 0/1 targets the node's first character — the line-start position
    // postcss already resolved for it.
    if (leading.includes('\t')) {
      stylelint.utils.report({
        ruleName,
        result,
        message: messages.tab,
        node,
        index: 0,
        endIndex: 1,
      });
    } else if (width % 2 !== 0) {
      stylelint.utils.report({
        ruleName,
        result,
        message: messages.odd(width),
        node,
        index: 0,
        endIndex: 1,
      });
    }
  });
});

export default plugin;
export { ruleName, messages };
