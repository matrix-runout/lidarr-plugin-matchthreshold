# Match Threshold for Lidarr

Lidarr rejects an import when the files don't match the MusicBrainz release closely enough:

```text
Album match is not close enough: 78.8% vs 80% [artist, album, country]
Worst track match: 55.0% vs 60% [track title]
```

The 80% and 60% values are hardcoded in Lidarr. This plugin makes them settings.

Lidarr also rejects a download that matched a different release of an album when it has fewer tracks than the files you have, even when the download is a higher quality:

```text
Has fewer tracks than existing release
```

This plugin adds an option to accept those downloads when they're a quality upgrade. See [Quality upgrades with fewer tracks](#quality-upgrades-with-fewer-tracks).

Lidarr also rejects search results for an album that has no track lengths in MusicBrainz:

```text
Album duration is 0, unable to validate size until it is available
```

This plugin adds an option to accept those results for albums you don't have yet. See [Albums with no track lengths](#albums-with-no-track-lengths).

## Install

1. In Lidarr, go to **System > Plugins**.
2. Paste `https://github.com/matrix-runout/lidarr-plugin-matchthreshold` and select **Install**.
3. Restart Lidarr.

Plugins need a Lidarr build with plugin support (the nightly/plugins branch).

### Installed before the move to matrix-runout?

This repository moved to `matrix-runout/lidarr-plugin-matchthreshold` from its previous GitHub account. Your existing install keeps working, and Lidarr still finds updates because GitHub redirects the old address. Lidarr keeps each plugin in a folder named after the repository owner, though, so the first update after the move installs into a new folder next to the old one.

The current release removes the old copy on its first start and logs a warning asking you to restart Lidarr. After one restart, a single copy loads. Lidarr keeps your Match Threshold settings.

If **System > Plugins** still lists Match Threshold twice after the restart, uninstall both, install from `https://github.com/matrix-runout/lidarr-plugin-matchthreshold`, and restart Lidarr.

## Configure

1. Back up your music library and your Lidarr database.
2. Go to **Settings > Metadata** and open **Match Threshold**.
3. Select **Enable**.
4. Set the values.
5. If any value is below Lidarr's default, or **Fewer tracks: allow for a quality upgrade** is selected, select **Backed up and accept data-loss risk**. You can't save those settings without it.
6. Save.

> **Warning:** This plugin can lead to data loss. A lowered minimum lets Lidarr import the wrong release, and a wrong import can replace or remove files you already have. Keep a current backup and a recycle bin (Settings > Media Management).

While **Backed up and accept data-loss risk** is cleared, any value below Lidarr's default is ignored and Lidarr's 80% and 60% are used. The fewer-tracks option is ignored too. Lidarr logs a warning once when this happens. Values above the defaults don't need the checkbox.

The lowest values allowed are 60% for album match and 40% for track match. Below those, a "match" is usually a different album by the same artist, or a different song. A value saved below them by an earlier version is treated as the lowest allowed value.

There are two sets of minimums. Which set applies depends on whether the album already has files:

| Setting | Lidarr default | Lowest allowed | Applies to |
|---|---|---|---|
| Missing albums: minimum album match (%) | 80 | 60 | Downloads of albums with no files yet, and files already in your library when Lidarr rescans them. Below this, the import is rejected with "Album match is not close enough". |
| Missing albums: minimum track match (%) | 60 | 40 | Downloads of albums with no files yet. Below this for any track, the import is rejected with "Worst track match". |
| Replacing files: minimum album match (%) | 80 | 60 | Downloads of albums that already have files, such as quality upgrades. |
| Replacing files: minimum track match (%) | 60 | 40 | Downloads of albums that already have files. |

A common setup is to lower only the missing-albums values, for example to 75, and leave replacing files at 80 and 60. Missing albums then fill in more easily, and a loose match can't overwrite music you already have.

When the two sets differ, a rejection message ends with the set that was used, for example `(album already has files, replacing-files setting used)`. If the plugin can't check the album's existing files, it uses the stricter value of each pair.

Changes apply to the next import. You don't need to restart.

Saving a value below Lidarr's default shows a warning in the dialog. You also get a warning when replacing files is set looser than missing albums. Select **Save** again to confirm. On the Metadata page, the card lists the settings under "Metadata". Lidarr's card shows setting names only, not their values.

While the entry is disabled, the plugin uses Lidarr's built-in 80% and 60% and rejects releases with fewer tracks, so the result is the same as without the plugin.

The Match Threshold entry doesn't write any metadata files. It sits under Metadata only because that's the place Lidarr gives a plugin a settings page.

## Quality upgrades with fewer tracks

An album in MusicBrainz often has several releases, such as a 12-track standard edition and a 14-track deluxe edition. When a download matches a different release than the one you have, Lidarr rejects it if it has fewer tracks than you have files. Quality doesn't matter: a 12-track FLAC download can't replace 14 MP3 files.

Two settings change that:

| Setting | Default | What it does |
|---|---|---|
| Fewer tracks: allow for a quality upgrade | Off | Accepts a download with fewer tracks when it's a quality upgrade. |
| Fewer tracks: most tracks to give up | 2 | The download can be short by this many tracks at most. Allowed values are 1 to 99. |

A download is a quality upgrade when both of these are true:

- No new file is a lower quality than any file you have for the album.
- The lowest-quality new file is a higher quality than the lowest-quality file you have.

So FLAC replaces MP3, and an all-FLAC download replaces an album that mixes FLAC and MP3. An MP3 download never replaces an album that has a FLAC file.

Quality order comes from the artist's quality profile. The profile must have **Upgrades Allowed** selected and must allow the new quality. A proper or repack of the same quality doesn't count. A file with an unknown quality, or a quality that isn't in the profile, can't be compared, so the download is rejected.

Every file in the download must also be one that Lidarr will import. Lidarr checks each file on its own, for example that it matches its MusicBrainz track at 60% or better and that there's enough free space. Lidarr removes all the files you have as soon as one new track imports, so a download with a file that wouldn't import is rejected.

> **Warning:** When Lidarr imports a different release, it removes the files of the release you had. Your library loses the tracks the new release doesn't have. With a recycle bin set (Settings > Media Management), they go there.

The plugin checks the cap before the import starts. Lidarr removes the files you have before it writes the new ones, as it does for any upgrade that changes release. If the import then fails partway, for example because the disk fills up, more tracks can be missing than the cap allows. The recycle bin is how you get them back.

The option needs **Backed up and accept data-loss risk**. It applies to downloads only, not to files already in your library when Lidarr rescans them.

When the option is on and a download is still rejected, the message says why:

```text
Has fewer tracks than existing release (3 fewer, at most 2 allowed)
Has fewer tracks than existing release (not a quality upgrade)
Has fewer tracks than existing release (not every track would import: a track match is below 60%)
```

Lidarr's other checks still apply. The download must still pass the album and track match minimums.

## Albums with no track lengths

Lidarr's size limits depend on the length of the album. When MusicBrainz has no track lengths for it, Lidarr rejects its search results. That includes qualities set to a minimum of 0 and an unlimited maximum, which is Lidarr's default for lossless.

**Unknown album length: accept for missing albums** changes that. It's off by default.

| Album | Option off (Lidarr's behavior) | Option on |
|---|---|---|
| Has no files | Rejected | Accepted without a size check |
| Has any files | Rejected | Always rejected |

With the option off, Lidarr still accepts a result when the indexer doesn't report its size, or when the quality's minimum size is empty rather than 0 and its maximum is unlimited.

A result can cover several albums, such as a discography. With the option on, if any of them has no known length, the result is rejected when you have files for any album in it, and accepted otherwise.

With the option on, a rejection links to the MusicBrainz release to fix:

```text
Album duration is 0, unable to validate size until it is available (album already has files). Add track lengths in MusicBrainz, then refresh the artist: https://musicbrainz.org/release/...
```

When the size check is skipped for a missing album, Lidarr logs a warning with the same link, once per album until Lidarr restarts.

Without a size check, a result that is far too small or too large for the album can be downloaded. Lidarr's other search checks and the import match minimums still apply. Adding the track lengths in MusicBrainz brings the size check back. Lidarr can take some hours to receive a MusicBrainz edit.

The option doesn't need **Backed up and accept data-loss risk**, because it only skips the size check for albums that have no files.

## Choosing a value

Lowering the minimum lets more albums import automatically. It also lets more wrong matches import, such as a different edition, a regional release, or a different album with a similar name. Lower it a little at a time. Something like 75% fixes most near misses caused by a missing country or a slightly different album title.

The bracketed list in the rejection message shows what cost points. Fixing the cause is often a better option than lowering the threshold:

- **country**: Tag the files with the release country, or pick a release with a country set in MusicBrainz.
- **artist** or **album**: Retag the files to match MusicBrainz, for example with MusicBrainz Picard.

To import a single album without changing any setting, use **Manual Import**.

## How it works

Lidarr runs a list of checks on search results and another on imports, and every check must pass. A plugin can add a check but has no supported way to remove a built-in one. This plugin:

1. Adds `ConfigurableCloseAlbumMatchSpecification`, a copy of Lidarr's `CloseAlbumMatchSpecification` that reads its two thresholds from the settings above.
2. Adds `ConfigurableMoreTracksSpecification`, a copy of Lidarr's `MoreTracksSpecification` with the quality-upgrade exception.
3. Adds `ConfigurableAcceptableSizeSpecification`, which handles albums with no known length and passes every other album to Lidarr's `AcceptableSizeSpecification`.
4. At startup, removes Lidarr's built-in `CloseAlbumMatchSpecification` and `MoreTracksSpecification` from the import decision maker's list of checks, and `AcceptableSizeSpecification` from the download decision maker's list.

Step 4 uses reflection on two private fields (`ImportDecisionMaker._albumSpecifications` and `DownloadDecisionMaker._specifications`). If a future Lidarr version renames a field or one of the classes, the plugin logs an error at startup and leaves that built-in check in place. Lidarr keeps its own behavior for it, and the matching settings have no effect until the plugin is updated. The checks are replaced independently, so one can work when another doesn't. Look for `Match Threshold:` in the Lidarr log to see which happened:

- `replaced Lidarr's built-in album match check with the configurable one`: the match minimums are working.
- `replaced Lidarr's built-in fewer-tracks check with the configurable one`: the fewer-tracks option is working.
- `replaced Lidarr's built-in size check with the configurable one`: the unknown-length option is working.
- `could not find Lidarr's checks`: this Lidarr version isn't supported yet. The message names the check that wasn't replaced.

## Build

```sh
python3 scripts/prepare-lidarr.py   # downloads and verifies Lidarr 3.1.3 reference assemblies
dotnet build MatchThreshold.sln -c Release
dotnet test tests/MatchThreshold.Test/MatchThreshold.Test.csproj -c Release
```

The plugin package is written to `_temp/bin/Release/net8.0/MatchThreshold/Lidarr.Plugin.MatchThreshold.net8.0.zip`. For Lidarr 4.x, build with `-p:PluginTargetFramework=net10.0` against Lidarr 4.x reference assemblies; see `.github/workflows/build.yml`.

## Changelog

Release numbers come from the build number, so the sequence has gaps. Unreleased lists changes that aren't in a release yet.

### Unreleased

- Added **Unknown album length: accept for missing albums**. Albums with no track lengths in MusicBrainz skip the size check when you have no files for them, and are always rejected when you do. The rejection or log warning links to the MusicBrainz release to fix. Off by default.
- The plugin now also replaces Lidarr's built-in `AcceptableSizeSpecification` at startup. With the new option off, searches behave as before.

### 1.0.0.17 (2026-12-14)

- Added **Fewer tracks: allow for a quality upgrade** and **Fewer tracks: most tracks to give up**. A download with fewer tracks than the release you have can now replace it when it's a quality upgrade. Off by default, and needs **Backed up and accept data-loss risk**.
- The plugin now also replaces Lidarr's built-in `MoreTracksSpecification` at startup. With the new option off, imports behave as before.

### 1.0.0.12 (2026-12-03)

- No change to the plugin. Added review tooling configuration to the repository.

### 1.0.0.10 (2026-11-29)

- On its first start, removes the copy of the plugin left in the previous owner's folder and asks for a restart.

### 1.0.0.8 (2026-11-27)

- Moved the repository to `matrix-runout/lidarr-plugin-matchthreshold`.

### 1.0.0.6 (2026-11-25)

- Added lowest allowed values: 60% for album match and 40% for track match.
- Shortened the warnings in the settings dialog.

### 1.0.0.5 (2026-11-24)

- Added **Backed up and accept data-loss risk**. Values below Lidarr's defaults can't be saved, and aren't used, without it.

### 1.0.0.4 (2026-11-24)

- Added separate minimums for missing albums and for downloads that replace files.

### 1.0.0.3 (2026-11-24)

- Saving a value below Lidarr's default now shows a warning in the settings dialog.

### 1.0.0.2 (2026-11-24)

- First release. Album match and track match minimums are settings.
