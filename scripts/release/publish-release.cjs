'use strict';

const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { planFromGit, validateAssets, expectedAssets, assertReleaseReady } = require('./release.cjs');
const { assertHistoricalSource, assertHistoricalTag,
  assertHistoricalAssetMetadata, assertHistoricalAssetBytes } = require('./historical-release.cjs');

async function findRelease(github, repo, tag) {
  try {
    return (await github.rest.repos.getReleaseByTag({ ...repo, tag })).data;
  } catch (error) {
    if (error.status !== 404) throw error;
    return null;
  }
}

async function verifyRemote(github, repo, release, plan) {
  assertHistoricalSource(plan);
  const assets = await github.paginate(github.rest.repos.listReleaseAssets, {
    ...repo, release_id: release.id, per_page: 100
  });
  if (assets.length !== 4 || new Set(assets.map(asset => asset.name)).size !== 4 ||
      assets.some(asset => !expectedAssets(plan.version).includes(asset.name))) {
    throw new Error('Remote release has missing or unexpected assets');
  }
  if (plan.version === '0.1.0') {
    for (const asset of assets) assertHistoricalAssetMetadata(asset);
  }
  const directory = fs.mkdtempSync(path.join(process.env.RUNNER_TEMP ?? os.tmpdir(), 'missionview-verify-'));
  try {
    for (const asset of assets) {
      const response = await github.rest.repos.getReleaseAsset({
        ...repo, asset_id: asset.id, headers: { accept: 'application/octet-stream' }
      });
      const data = Buffer.from(response.data);
      if (plan.version === '0.1.0') assertHistoricalAssetBytes(asset.name, data);
      fs.writeFileSync(path.join(directory, asset.name), data);
    }
    validateAssets(directory, plan);
  } finally {
    fs.rmSync(directory, { recursive: true });
  }
}

async function resolveTagCommit(github, repo, target) {
  while (target.type === 'tag') {
    target = (await github.rest.git.getTag({ ...repo, tag_sha: target.sha })).data.object;
  }
  if (target.type !== 'commit' || !/^[a-f0-9]{40}$/.test(target.sha)) {
    throw new Error('Release tag must resolve to a commit');
  }
  return target.sha;
}

async function verifyPreviousRelease(github, repo, tag, equivalence = null) {
  const previous = await findRelease(github, repo, tag);
  if (!previous || previous.draft) {
    throw new Error(`Previous release ${tag} is incomplete; resolve it before advancing the sequence`);
  }
  const ref = (await github.rest.git.getRef({ ...repo, ref: `tags/${tag}` })).data;
  if (tag === 'v0.1.0') {
    assertHistoricalTag(ref);
    if (previous.prerelease || !previous.published_at) {
      throw new Error('Historical v0.1.0 must remain a published stable release');
    }
  }
  if (equivalence && (ref.object.type !== 'tag' || ref.object.sha !== equivalence.originalTagObject ||
      tag !== equivalence.originalTag || previous.prerelease || !previous.published_at)) {
    throw new Error('Original published release or annotated tag changed during equivalence verification');
  }
  const sha = await resolveTagCommit(github, repo, ref.object);
  if (equivalence && sha !== equivalence.originalSourceSha) {
    throw new Error('Original release source differs from the verified history');
  }
  await verifyRemote(github, repo, previous, { version: tag.slice(1), sha });
}

async function prepare({ github, context, core }) {
  const plan = planFromGit(context.sha, true);
  if (plan.historyEquivalence?.alreadyPublishedEquivalent) {
    await verifyPreviousRelease(github, context.repo, plan.historyEquivalence.originalTag, plan.historyEquivalence);
    core.notice(`Verified original ${plan.historyEquivalence.originalTag} for equivalent workflow ${context.sha}; nothing to publish.`);
    core.setOutput('publish', 'false');
    return;
  }
  if (plan.version === '0.1.0') {
    assertHistoricalSource(plan);
    await verifyPreviousRelease(github, context.repo, plan.tag);
    core.notice('Verified immutable original v0.1.0; nothing to publish.');
    core.setOutput('publish', 'false');
    return;
  }
  const release = await findRelease(github, context.repo, plan.tag);
  if (release && !release.draft) {
    await verifyRemote(github, context.repo, release, plan);
    core.notice(`Verified existing ${plan.tag}; keeping published assets unchanged.`);
    core.setOutput('publish', 'false');
    return;
  }
  const head = await github.rest.git.getRef({ ...context.repo, ref: 'heads/main' });
  if (head.data.object.sha !== context.sha) {
    core.notice('A newer main commit exists; this run will not publish.');
    core.setOutput('publish', 'false');
    return;
  }
  assertReleaseReady(JSON.parse(fs.readFileSync('installer/release-readiness.json', 'utf8')));
  if (!plan.existingTag && plan.previousTag) {
    await verifyPreviousRelease(github, context.repo, plan.previousTag, plan.historyEquivalence ?? null);
  }
  core.setOutput('publish', 'true');
  core.setOutput('plan', JSON.stringify(plan));
  core.setOutput('version', plan.version);
}

async function publish({ github, context, core }, plan, directory) {
  if (plan.tag !== `v${plan.version}`) throw new Error('Release tag differs from plan version');
  validateAssets(directory, plan);
  const repo = context.repo;
  if (plan.sha !== context.sha) throw new Error('Release SHA differs from workflow SHA');
  if (plan.version === '0.1.0') {
    await verifyPreviousRelease(github, repo, plan.tag);
    core.notice('Verified immutable original v0.1.0; nothing to publish.');
    return;
  }
  const head = await github.rest.git.getRef({ ...repo, ref: 'heads/main' });
  if (head.data.object.sha !== plan.sha) throw new Error('Main advanced during packaging; rerun the latest SHA');
  assertReleaseReady(JSON.parse(fs.readFileSync('installer/release-readiness.json', 'utf8')));
  let tagRef;
  try {
    tagRef = (await github.rest.git.getRef({ ...repo, ref: `tags/${plan.tag}` })).data;
  } catch (error) {
    if (error.status !== 404) throw error;
    const tag = (await github.rest.git.createTag({
      ...repo, tag: plan.tag, message: `MissionView release ${plan.tag}\n\nSource: ${plan.sha}`,
      object: plan.sha, type: 'commit'
    })).data;
    tagRef = (await github.rest.git.createRef({
      ...repo, ref: `refs/tags/${plan.tag}`, sha: tag.sha
    })).data;
  }
  const tagCommit = await resolveTagCommit(github, repo, tagRef.object);
  if (tagCommit !== plan.sha) throw new Error('Refusing to move an existing tag');
  let release = await findRelease(github, repo, plan.tag);
  if (release && !release.draft) {
    await verifyRemote(github, repo, release, plan);
    core.notice(`Verified existing ${plan.tag}; nothing to publish.`);
    return;
  }
  if (!release) {
    release = (await github.rest.repos.createRelease({
      ...repo, tag_name: plan.tag, target_commitish: plan.sha,
      name: `Amon View ${plan.version}`, draft: true, prerelease: false,
      body: `New profiles use **Win+W** for Overview instead of Widgets and **Win+Shift+W** for App Exposé. Updates keep your saved shortcuts, including F13.\n\n` +
        `**Settings → Desktop** groups six options: the virtual desktop strip, current and other desktop previews, assigned backgrounds, interactive icons and file drag switching. New standard profiles and confirmed resets start with all six on. Desktop cards share a single window order per refresh.\n\n` +
        `**Before sharing your screen**, turn off **Show windows from other desktops** to keep those windows private. Dragging an icon changes its position on the Windows desktop. High contrast hides card previews and backgrounds. Some desktop actions require Windows 11 x64 build 26200.9711.\n\n` +
        `### Install or update\n\n` +
        `Requires Windows 11 x64 24H2 (build 26100) or later. Verify \`MissionView-${plan.version}-Setup.exe\` against \`SHA256SUMS.txt\`. The installer is unsigned and may trigger SmartScreen. Quit Amon View from the tray in all sessions.\n\n` +
        `- **1.2.18, 1.2.17, 1.2.14 or 1.2.2:** keep the verified Program Files installation and run Setup.\n` +
        `- **1.2.19:** uninstall it through Windows Settings → Apps → Installed apps first, then run Setup. Keep your local profile. Setup cannot verify this version for an in-place upgrade.\n` +
        `- **Older per-user copy:** remove that copy through Installed apps before running Setup.\n\n` +
        `Open Amon View from Start. For a single administrator session, choose Settings → General → Restart as administrator. Desktop options are unavailable in that session. The ZIP cannot enable administrator access.\n\n` +
        `[Upgrade guide](https://github.com/${repo.owner}/${repo.repo}/blob/${plan.sha}/docs/guide.md#upgrade-instructions) · Source: ${plan.sha}`
    })).data;
  }
  const previousAssets = await github.paginate(github.rest.repos.listReleaseAssets, {
    ...repo, release_id: release.id, per_page: 100
  });
  if (previousAssets.some(asset => !expectedAssets(plan.version).includes(asset.name))) {
    throw new Error('Refusing to replace unknown assets in an existing draft');
  }
  for (const asset of previousAssets) {
    await github.rest.repos.deleteReleaseAsset({ ...repo, asset_id: asset.id });
  }
  for (const name of expectedAssets(plan.version)) {
    const data = fs.readFileSync(path.join(directory, name));
    await github.rest.repos.uploadReleaseAsset({
      ...repo, release_id: release.id, name, data,
      headers: { 'content-type': 'application/octet-stream', 'content-length': data.length }
    });
  }
  await verifyRemote(github, repo, release, plan);
  const latestHead = await github.rest.git.getRef({ ...repo, ref: 'heads/main' });
  if (latestHead.data.object.sha !== plan.sha) {
    throw new Error('Main advanced during transfers; keeping the release draft for review');
  }
  await github.rest.repos.updateRelease({ ...repo, release_id: release.id, draft: false, make_latest: 'true' });
  core.notice(`Published ${plan.tag} from ${plan.sha}.`);
}

module.exports = { prepare, publish, findRelease, verifyRemote, verifyPreviousRelease };
