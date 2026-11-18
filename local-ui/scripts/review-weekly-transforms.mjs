// The historical weekly report panel reads verified local reports in standalone builds.
export const reviewWeeklyTransforms = [
  ['experiments-panel-controller.mjs',
    "import {state, runtime} from './core/state.mjs';",
    "import {state, runtime} from './core/state.mjs';\nimport {api} from './core/api.mjs';\nimport {readLocalWeeklyReports} from './local/review-weekly.mjs';"],
  ['experiments-panel-controller.mjs',
    "renderReportReview(data, {account:account(), ai:reviewAiView()})",
    "renderReportReview(data, {account:account(), ai:{status:'ready', data}})"],
  ['experiments-panel-controller.mjs',
    "  void loadReviewAi(account());\n  const current = () => ticket === sequence && session === runtime.sessionEpoch && state.page === 'ai-reports';\n  // Only the weekly-report archive is shown, and it comes with the AI state; no review collections are read.\n  data = {};\n  if (current()) paint();",
    "  const selectedAccount = account();\n  const current = () => ticket === sequence && session === runtime.sessionEpoch && state.page === 'ai-reports' && account() === selectedAccount;\n  try {\n    const reports = await readLocalWeeklyReports(api, selectedAccount, current);\n    if (current() && reports) data = {weekly:reports};\n  } catch {\n    if (current()) panelError = true;\n  }\n  if (current()) paint();"],
];
