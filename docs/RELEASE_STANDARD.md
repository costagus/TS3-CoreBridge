[Hub](../README.md) · [Public releases](../release/README.md) · [Developer notes](README.md)

# CoreBridge release standard

Use one entry per module. **Planned** means a proposal. **WIP** means an experiment with no public download. **Released** means players can download a tested package from a permanent release page.

## Names for new releases

| Item | Pattern | Example |
|---|---|---|
| ID | Lowercase, no spaces | `casindex` |
| Package | `TS3_CoreBridge_<Module>_v<X.Y.Z>.zip` | `TS3_CoreBridge_CASIndex_v1.0.0.zip` |
| Git tag | `<id>-v<X.Y.Z>` | `casindex-v1.0.0` |
| Module | `CoreBridge/modules/<id>.json` | `CoreBridge/modules/casindex.json` |
| Badge | `release/branding/<id>_badge.svg` | [CAS Index](../release/branding/casindex_badge.svg) |
| Banner | `release/branding/banner_corebridge_<id>_v<major>.svg` | [CAS Index family](../release/branding/banner_corebridge_casindex_v1.svg) |

The CAS names illustrate the convention. CAS Index is WIP. Preserve historical tags and assets, including SimFluidity’s `v1.2.0` and `TS3_CoreBridge_SimFluidity_v1.2.zip`. The banner suffix identifies an artwork family. Read the status and release tag for availability.

## Before publishing

1. Record the module version, base dependency, game patches, known conflicts and uninstall path. Separate live tests from offline checks and expected compatibility. Keep one ASI loader.
2. Check the module ID and revision against the resolver. Bump the revision when the patch plan changes. Keep development options off and write UTF-8 without BOM. Test both the intended preset and fallback behavior.
3. Build and run the [offline suites](../tests/run_all_tests.ps1). Check clean install, upgrade, removal, a live save and reload. Keep a backup. Record the world, save, mods, duration, sample counts and units. Include regressions and outliers alongside any improvement.
4. Review the art on white and dark blue. Use vector outlines, a blue glass rim and a unique medallion. Reserve green for status, the main download and small accents. Export a transparent PNG and a white JPG under 400 KB. Keep older editions.

## Publish once, then sync

- **GitHub** · Fill the [release template](../templates/GITHUB_RELEASE_TEMPLATE.md), attach the tested archive and record its SHA-256. Check the tag and asset link before changing the [shelf](../README.md#mod-shelf), [release index](../release/README.md) and [research index](README.md).
- **Tumblr** · Use the [lowercase post](../templates/TUMBLR_MODULE_POST_TEMPLATE.md). Update the [masterpost](../tumblr/masterpost.html), theme shelf and [preview](../tumblr/preview.html) together. Point downloads at the exact release.
- **Ko-fi** · Share the same banner, version, one change, one caveat and the GitHub release link. Keep the download free.
- **ModTheSims** · Use the white JPG, matching archive, requirements, conflict notes, removal instructions and change log. Check any mirrored archive against the GitHub hash.

Open every link as a reader. For a regression, mark the affected version on all four pages, link the last working release and publish fixes under a new tag.
