# Changelog

All notable changes to Rivendell are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

## [0.12.0] - 2027-01-01

### Added

- `./rv delete NAME` deletes one backup, after asking if you are sure. The **Backups** page has the command for each, beside the one that restores it ([#296](https://github.com/bfren/rivendell/issues/296)).
- The **Backups** page says why each backup was made: on schedule, by hand, or before an upgrade or a restore. Those from earlier versions have no reason ([#295](https://github.com/bfren/rivendell/issues/295)).
- In a zone's **History**, each reason has a tooltip that says what it means. On a touch screen, tap the reason to see it ([#289](https://github.com/bfren/rivendell/issues/289)).

### Changed

- The **Backups** page says how long backups are kept, and how to change that. If you change `BACKUP_KEEP_FOR`, run `docker compose up -d --wait` at home, so that the page shows the new time ([#287](https://github.com/bfren/rivendell/issues/287)).
- `./rv upgrade` refuses a version older than the one you have, and says how to go back with `./rv restore`. The app doesn't start with a newer version's database ([#291](https://github.com/bfren/rivendell/issues/291)).
- `./rv` fails if you give it a command that doesn't exist, and `--help` after a command only shows help. Before, `./rv provider --help` and `./rv alerts --help` went on to start Rivendell ([#291](https://github.com/bfren/rivendell/issues/291)).
- Rivendell runs on [Merlin 1.0.0](https://github.com/bfren/merlin/releases/tag/v1.0.0), [Wrap 3.0.0](https://github.com/bfren/wrap/releases/tag/v3.0.0) and [Tabler 1.8.8](https://github.com/tabler/tabler/releases/tag/%40tabler/core%401.8.8). None of them is a prerelease now ([#307](https://github.com/bfren/rivendell/issues/307)).
- The logo matches my other projects': the dot is amber, and the name has a capital letter. The icon in the browser's tab is larger and sharper ([#301](https://github.com/bfren/rivendell/issues/301)).

### Fixed

- If `BACKUP_KEEP_FOR` has no unit, such as `28`, backups are kept for 28 days, and `./rv check` warns you. Before, all but the newest 7 were deleted ([#288](https://github.com/bfren/rivendell/issues/288)).
- The [deployment guide](deploy/README.md#backups) says which units `BACKUP_KEEP_FOR` takes: `hr`, `day` or `wk`, with no space before them ([#293](https://github.com/bfren/rivendell/issues/293)).
- Settings in `.env` can have quotes, and `BACKUP_KEEP_FOR` can have spaces around its `=`, as Docker Compose allows. Before, quotes around `BF_TZ` gave backups names in UTC, and `./rv provider` broke a quoted `SECONDARIES` ([#287](https://github.com/bfren/rivendell/issues/287), [#291](https://github.com/bfren/rivendell/issues/291)).
- An upgrade at home keeps the tunnel's port, if yours isn't 51820. It says to make any other changes of your own to `wg-rivendell.conf` again ([#291](https://github.com/bfren/rivendell/issues/291)).
- `./rv check` on the remote says when `wg-rivendell.conf` is missing. Before, it ended with an error ([#291](https://github.com/bfren/rivendell/issues/291)).
- If deleting a backup is cut off, what is left of it is no longer listed as a backup ([#296](https://github.com/bfren/rivendell/issues/296)).

### Security

- `./rv check` prints the name of a key from BIND's log exactly as it is. Before, in some shells, someone who controlled the remote could use that name to send control codes to your terminal ([#291](https://github.com/bfren/rivendell/issues/291)).

## [0.11.5] - 2026-12-31

### Changed

- The [examples for Caddy](deploy/proxy) compress pages and stylesheets, so that there is less to download. If you run Caddy itself, add `encode zstd gzip` to your own Caddyfile where the example has it, and reload Caddy; with bfren/caddy-proxy there is nothing to do ([#282](https://github.com/bfren/rivendell/issues/282)).
- The file of icons that pages use is 1.8 KB instead of 1.1 MB, because it has only the icons in use ([#280](https://github.com/bfren/rivendell/issues/280)).
- When something fails in the app, the log says which file and line the error came from ([#281](https://github.com/bfren/rivendell/issues/281)).

## [0.11.4] - 2026-12-30

### Changed

- Rivendell runs on [Merlin 1.0.0-rc.7](https://github.com/bfren/merlin/releases/tag/v1.0.0-rc.7) and [Wrap 3.0.0-rc.7](https://github.com/bfren/wrap/releases/tag/v3.0.0-rc.7) ([#275](https://github.com/bfren/rivendell/issues/275)).

## [0.11.3] - 2026-12-29

### Changed

- A zone's **History** shows edits made within 10 minutes of each other as one row, so that you can compare or undo them together. **Show each** lists them one by one ([#269](https://github.com/bfren/rivendell/issues/269)).
- An A or AAAA record that is given a whole network, such as `2001:db8:1:2::/64`, says so, and asks for one address from it. Before, it said only that it was not an address ([#267](https://github.com/bfren/rivendell/issues/267)).
- The steps for Hurricane Electric say why to add a zone there as soon as its nameservers are listed at your registrar, and what to do if it refuses the zone ([#127](https://github.com/bfren/rivendell/issues/127)).

## [0.11.2] - 2026-12-28

### Changed

- The [settings](deploy/README.md#settings), and what to do [if the remote's address changes](deploy/README.md#if-the-remotes-address-changes), have moved from the README to the deployment guide. Both pages are easier to scan, and the README has new [FAQs](README.md#faqs), such as what leaves your home ([#259](https://github.com/bfren/rivendell/issues/259)).

### Fixed

- When a box for longer text, such as a TXT record's **Text**, has a mistake in it, its red X is level with the first line. Before, it was too low ([#261](https://github.com/bfren/rivendell/issues/261)).

## [0.11.1] - 2026-12-28

### Changed

- The **Status** page has a new row, **Providers let in**. It says whether the relay lets in the addresses of the providers that your zones use, and what to run on the remote if not ([#254](https://github.com/bfren/rivendell/issues/254)).
- The steps for a new zone include letting Hetzner in, in case you have taken its addresses out of `SECONDARIES`. For any provider, skip that step if **Providers let in** is green ([#254](https://github.com/bfren/rivendell/issues/254)).

### Fixed

- 1984 can copy zones, because Rivendell now has the address that it transfers from. If you have already added 1984, edit it to put `93.95.224.6` in both **Transfer addresses** and **Notify addresses**, then do what **Providers let in** says ([#253](https://github.com/bfren/rivendell/issues/253)).

## [0.11.0] - 2026-12-27

### Added

- Each zone can choose which of its providers' nameservers to use, under **Nameservers** in its **Settings**, for a registrar that allows only a few. Those that you untick are left out of the zone's NS records, and Rivendell doesn't expect the registrar to list them. All are ticked until you change them ([#249](https://github.com/bfren/rivendell/issues/249)).

### Changed

- On a phone, **Edit** and **Delete** are beside a record's name, its TTL has a line of its own, and the spacing is even ([#248](https://github.com/bfren/rivendell/pull/248)).

## [0.10.1] - 2026-12-27

### Changed

- In the menu, **Backups** comes before **Status**, which is now last ([#244](https://github.com/bfren/rivendell/issues/244)).

## [0.10.0] - 2026-12-27

### Added

- Home backs up everything every day at 23:00, and `./rv backup` does it at any time on either machine. Backups are kept for 28 days, and are on the same disk as Rivendell, so [keep a copy somewhere else](deploy/README.md#keep-a-copy-somewhere-else) ([#236](https://github.com/bfren/rivendell/issues/236)).
- `./rv restore NAME` puts everything back from a backup, after backing up what is there now ([#236](https://github.com/bfren/rivendell/issues/236)).
- A new **Backups** page lists home's backups, with the command that restores each ([#236](https://github.com/bfren/rivendell/issues/236)).
- An alert is sent when home has had no backup for 36 hours, and `./rv check` warns when the newest is older than that ([#236](https://github.com/bfren/rivendell/issues/236)).
- New settings in `.env`, which an upgrade adds: `BACKUP_KEEP_FOR` is how long backups are kept, and `BF_TZ`, at home, is the time zone of the daily one. Change `BF_TZ` if yours isn't `Europe/London` ([#236](https://github.com/bfren/rivendell/issues/236)).
- A provider can be deleted, which takes it off its zones and publishes them again. The page says what to do first at the registrar, and it is refused if a zone would be left with no nameservers ([#228](https://github.com/bfren/rivendell/issues/228)).
- Records of any type can be added, edited and deleted: **NS** is for delegations, and **Other** is for types with no fields of their own, such as TLSA ([#229](https://github.com/bfren/rivendell/issues/229)).
- When you import a zone, you can choose which records to bring in. A record that breaks one of Rivendell's rules no longer stops the rest: untick it ([#227](https://github.com/bfren/rivendell/issues/227)).
- The list of zones can show only those at one provider, from the provider's mark or its number of zones ([#226](https://github.com/bfren/rivendell/issues/226)).

### Changed

- `./rv upgrade` makes the same backup first, in `v/backup` and not in `backups`, and `./rv restore` goes back to it. Copies from earlier upgrades stay in `backups` with your keys in them, so delete them with `sudo` once you no longer need them ([#236](https://github.com/bfren/rivendell/issues/236)).
- The warning about a provider that doesn't support TSIG is plainer, and is shown only when you choose one ([#225](https://github.com/bfren/rivendell/issues/225)).
- The providers that you can add are in order of name, with **Other** last ([#221](https://github.com/bfren/rivendell/issues/221)).
- Each page has its own title, so that tabs and bookmarks can be told apart ([#223](https://github.com/bfren/rivendell/issues/223)).
- The list of zones doesn't show the serial on a phone. It is still on the zone's page ([#224](https://github.com/bfren/rivendell/issues/224)).
- In the footer, **bfren** links to Rivendell's repository ([#222](https://github.com/bfren/rivendell/issues/222)).

### Fixed

- When the remote's address has changed, `./rv check` says to restart the tunnel too, which would otherwise go on using the old address ([#232](https://github.com/bfren/rivendell/issues/232)).

## [0.9.0] - 2026-12-26

### Added

- A provider that doesn't support TSIG can be used, by unticking **Provider supports TSIG** for an **Other** provider. It is let in by its address alone, which is [less safe](deploy/README.md#step-6-add-your-domain-and-a-dns-provider), so Rivendell warns about it ([#215](https://github.com/bfren/rivendell/issues/215)).
- 1984 and FreeDNS (afraid.org) are in the list of providers, with nothing to fill in. Neither supports TSIG, and neither has been tried with a real zone yet ([#126](https://github.com/bfren/rivendell/issues/126), [#215](https://github.com/bfren/rivendell/issues/215)).
- `./rv check` at home says when a provider has copied a zone without a key ([#215](https://github.com/bfren/rivendell/issues/215)).

### Changed

- Every page fits a phone, down to 320 pixels wide. The rows of a table are stacked there, so nothing is off the side of the screen but a long line of a zone file or of a check's output ([#218](https://github.com/bfren/rivendell/issues/218)).
- Copy buttons are larger on a touch screen, and tooltips show only for a mouse ([#218](https://github.com/bfren/rivendell/issues/218)).
- In the steps for setting up a provider, the copy buttons come before the values, as they do for a zone's records ([#218](https://github.com/bfren/rivendell/issues/218)).
- Providers that need a key have `(TSIG)` after their names, in the list of providers and where you choose them for a zone ([#215](https://github.com/bfren/rivendell/issues/215)).

## [0.8.0] - 2026-12-24

### Added

- The zones, the activity and a zone's history are in pages of 50, with **Previous** and **Next** buttons. The activity goes back through everything, and not only the latest 200 ([#201](https://github.com/bfren/rivendell/issues/201)).
- On the status page, each zone that is named links to its own page ([#205](https://github.com/bfren/rivendell/issues/205)).
- A zone's settings have a **Back** button at the top, as its other pages do ([#202](https://github.com/bfren/rivendell/issues/202)).
- The row that you point at in a list has a grey background ([#206](https://github.com/bfren/rivendell/issues/206)).

### Changed

- `./rv upgrade` at home asks whether you have already upgraded the remote, if the remote doesn't say which version it has, and stops unless you say yes. In a script, add `--remote-upgraded`. It asks from the upgrade after this one, because the old `rv` runs the upgrade ([#199](https://github.com/bfren/rivendell/issues/199)).
- A provider's mark is amber when at least one of its nameservers is up to date but not all of them are, whatever is wrong with the others. Before, it was red if one didn't serve the zone, and grey if one didn't answer ([#207](https://github.com/bfren/rivendell/issues/207)).
- The registrar's status comes after home and before the providers, in the list of zones and on a zone's page ([#200](https://github.com/bfren/rivendell/issues/200)).

## [0.7.1] - 2026-12-24

### Changed

- The steps to give your proxy [Rivendell's secret](deploy/README.md#the-proxys-secret) are short, and work wherever bfren/caddy-proxy keeps its files. Before, they wrote to `./sites`, which the proxy never saw if its files were elsewhere ([#187](https://github.com/bfren/rivendell/issues/187)).
- `./rv home` and `./rv upgrade` no longer print the proxy's secret, which stayed in the terminal's history. It is in `.env`, and the steps read it from there ([#187](https://github.com/bfren/rivendell/issues/187)).
- What to paste at Hetzner and Hurricane Electric is in the order of their own forms ([#191](https://github.com/bfren/rivendell/issues/191)).
- On a zone's page, a notice about a provider links to the steps for that provider, and not to the top of the settings ([#195](https://github.com/bfren/rivendell/issues/195)).
- The status page starts with the versions of Rivendell, the remote and BIND, and ends with the zones ([#188](https://github.com/bfren/rivendell/issues/188)).
- The step that lets a provider in at the remote says clearly that you do it once only, and not once for each zone ([#190](https://github.com/bfren/rivendell/issues/190)).

### Fixed

- `./rv upgrade` puts a new setting in `.env` beside those that it belongs with, and not at the end. It doesn't move those that are already there ([#187](https://github.com/bfren/rivendell/issues/187)).
- The steps for Hetzner no longer say that it doesn't ask for the key's name ([#191](https://github.com/bfren/rivendell/issues/191)).
- There is a gap under the notices on a zone's page ([#195](https://github.com/bfren/rivendell/issues/195)).

## [0.7.0] - 2026-12-24

### Added

- A zone's history has a **Changes** button on each version, which shows the lines that differ from the version before it. The form that restores a version links to how it differs from the current one ([#124](https://github.com/bfren/rivendell/issues/124)).
- A new **Activity** page lists the latest 200 things that happened across all zones: new versions, removed zones and changes of status ([#181](https://github.com/bfren/rivendell/issues/181)).
- `./rv alerts test` sends a test alert from either machine, and the status page has buttons that send one from home and from the remote ([#147](https://github.com/bfren/rivendell/issues/147)).
- Rivendell sends an alert when a provider's nameserver hasn't answered home for 4 hours. When none of them answers, it sends one alert that says home may be offline ([#173](https://github.com/bfren/rivendell/issues/173)).
- A zone that has had no new serial for 7 days, or for a quarter of its SOA expire time if that is less, is published again with a new serial and no other change, so that a provider that has stopped checking it shows as out of date. Its history gives the reason as `heartbeat` ([#151](https://github.com/bfren/rivendell/issues/151)).

### Changed

- **Breaking:** Rivendell believes the user name that the proxy sends only when the request also has a secret, in the header `X-Rivendell-Secret`. `./rv upgrade` at home makes the secret and prints it, and Rivendell says "You're not logged in" until you have [given it to your proxy](deploy/README.md#the-proxys-secret) ([#150](https://github.com/bfren/rivendell/issues/150)).
- **Breaking:** An ntfy topic must be `https`. `./rv upgrade` stops before changing anything if yours is `http`: give an `https` topic with `./rv alerts`, or [allow plain HTTP](deploy/README.md#a-topic-over-plain-http) with `NTFY_ALLOW_HTTP=true` in `.env` ([#153](https://github.com/bfren/rivendell/issues/153)).
- [deploy/README.md](deploy/README.md) asks for bfren/caddy-proxy 2.1.3 or later, which keeps the file with the proxy's secret private. Upgrade it before you give it the secret ([#163](https://github.com/bfren/rivendell/issues/163)).
- Alerts are optional on the remote, as they are at home: give `./rv remote` or `./rv alerts` no topic to send none ([#146](https://github.com/bfren/rivendell/issues/146)).
- `./rv upgrade` writes one line for each step, and shows what Docker said only if a step fails, or with `--verbose`. Docker's output goes from the upgrade after this one, because the old `rv` runs the upgrade ([#145](https://github.com/bfren/rivendell/issues/145)).
- A zone name that starts with a hyphen is refused, because BIND's tools read it as their options. A zone that already has such a name can't be saved until it is removed and added under another ([#156](https://github.com/bfren/rivendell/issues/156)).
- BIND answers up to 30 times a second in `named.conf`, and not 10, so that forged queries through the relay can't use up a provider's allowance ([#151](https://github.com/bfren/rivendell/issues/151)).
- Rivendell runs on [Merlin 1.0.0-rc.6](https://github.com/bfren/merlin/releases/tag/v1.0.0-rc.6), [Wrap 3.0.0-rc.6](https://github.com/bfren/wrap/releases/tag/v3.0.0-rc.6) and Tabler 1.8.5 ([#183](https://github.com/bfren/rivendell/issues/183)).

### Removed

- The addresses `/aot` and `/serial/next`, which only the AOT check used ([#158](https://github.com/bfren/rivendell/issues/158)).

### Fixed

- **Delete** and **Remove** go red again when they are pointed at ([#169](https://github.com/bfren/rivendell/issues/169)).

### Security

- Every reply has headers that stop it being shown in a frame on another site, and a Content-Security-Policy that lets only Rivendell's own files load or run ([#149](https://github.com/bfren/rivendell/issues/149), [#161](https://github.com/bfren/rivendell/issues/161)).
- `./rv upgrade` at home prints what the remote says its version is only if it is a version. It reads no more than 4096 bytes of the answer, waits no more than 10 seconds for it and follows no redirect ([#152](https://github.com/bfren/rivendell/issues/152), [#165](https://github.com/bfren/rivendell/issues/165), [#166](https://github.com/bfren/rivendell/issues/166)).

## [0.6.0] - 2026-12-23

### Added

- Rivendell sends an [ntfy](https://ntfy.sh) alert when a provider has been out of date for 4 hours, or when BIND hasn't been told about a change or hasn't loaded it for 10 minutes. After upgrading home, run `./rv alerts` to say where to send them ([#123](https://github.com/bfren/rivendell/issues/123), [#142](https://github.com/bfren/rivendell/issues/142)).
- Every page has a footer with the version and copyright ([#132](https://github.com/bfren/rivendell/issues/132)).

### Changed

- `.env` at home can be read only by the owner of its folder, because it has the ntfy token in it ([#123](https://github.com/bfren/rivendell/issues/123)).
- The status page shows whether everything between home and the providers is working: the tunnel, home's address, the remote's version, BIND and the zones. It loads quickly even when they are down ([#138](https://github.com/bfren/rivendell/issues/138)).
- On a zone's page, the records have a heading with **Add a record** beside it, and **Delete** and **Remove** are normal buttons with red text ([#137](https://github.com/bfren/rivendell/issues/137)).
- A server that doesn't serve a zone is marked in red, and one that is out of date in amber with an exclamation mark ([#134](https://github.com/bfren/rivendell/issues/134)).
- The list of providers shows how many zones use each one, and not their names ([#133](https://github.com/bfren/rivendell/issues/133)).

### Fixed

- A zone gets a new serial, and is published again, only when its zone file changes or it has a new key, and not when you save a comment or rename a provider. Restoring a version that changes only comments can be undone from the history ([#136](https://github.com/bfren/rivendell/issues/136)).

## [0.5.0] - 2026-12-23

### Added

- `./rv upgrade` at home stops before changing anything if the remote needs upgrading first. This works for upgrades from this version on ([#116](https://github.com/bfren/rivendell/issues/116)).
- [deploy/README.md](deploy/README.md) has the order for [moving a domain that is in use](deploy/README.md#moving-a-domain-that-is-in-use), and the CAA record that protects [certificates for DDNS names](deploy/README.md#certificates-for-ddns-names) ([#118](https://github.com/bfren/rivendell/issues/118)).

### Changed

- The steps to [upgrade](README.md#upgrade) say to upgrade the remote first and then home, which leaves nothing to wait for ([#116](https://github.com/bfren/rivendell/issues/116)).
- Rivendell runs on [Merlin 1.0.0-rc.5](https://github.com/bfren/merlin/releases/tag/v1.0.0-rc.5) and [Wrap 3.0.0-rc.5](https://github.com/bfren/wrap/releases/tag/v3.0.0-rc.5) ([#119](https://github.com/bfren/rivendell/issues/119)).

### Removed

- The steps to upgrade from 0.2.0 or earlier are no longer in `deploy/README.md`. They are still in [the one for 0.4.1](https://github.com/bfren/rivendell/blob/v0.4.1/deploy/README.md#upgrading) ([#118](https://github.com/bfren/rivendell/issues/118)).

### Fixed

- When the relay has only just started, `./rv check` waits up to three minutes for home before it says that the tunnel is down ([#116](https://github.com/bfren/rivendell/issues/116)).

## [0.4.1] - 2026-12-23

### Changed

- A provider's steps stay open until the registrar lists all of its nameservers. The zone's page says so until then ([#112](https://github.com/bfren/rivendell/issues/112)).
- Nameservers are last on a zone's page and in the preview of an import, below the records that can be edited ([#112](https://github.com/bfren/rivendell/issues/112)).

### Fixed

- The steps for each provider say when to list its nameservers at the registrar, with a button to copy each. Hurricane Electric's come before the zone is added there, because it refuses the zone otherwise ([#112](https://github.com/bfren/rivendell/issues/112)).

## [0.4.0] - 2026-12-23

### Changed

- A TTL is shown in seconds as well, such as "1 hour (3600)" ([#100](https://github.com/bfren/rivendell/issues/100)).
- On a wide screen, the fields of a form are side by side. A record's TTL is now beside its name, and a zone's "Negative-cache TTL" is called "Negative TTL" ([#101](https://github.com/bfren/rivendell/issues/101)).
- Ticking DDNS on a record fills in home's current address, and unticking it before saving puts back the address and TTL that were there ([#102](https://github.com/bfren/rivendell/issues/102)).
- On a zone's **History** page, "Current" is beside the serial ([#103](https://github.com/bfren/rivendell/issues/103)).
- **View zone file** is now called **AXFR** ([#103](https://github.com/bfren/rivendell/issues/103)).

### Fixed

- When the remote's address has changed, `./rv check` says that the button for a new key is in the zone's settings, where it is now ([#105](https://github.com/bfren/rivendell/issues/105)).

## [0.3.0] - 2026-12-23

### Added

- `./rv upgrade VERSION` upgrades a machine with one command: it gets the images, backs up, replaces the files, starts the new version and checks it. From 0.2.0, see [Upgrading](https://github.com/bfren/rivendell/blob/v0.4.1/deploy/README.md#upgrading) ([#88](https://github.com/bfren/rivendell/issues/88)).

### Changed

- The versions and the remote's address are in `.env` on each machine, which an upgrade keeps. Changes of your own to `docker-compose.yml` go in `docker-compose.override.yml`, which it never touches ([#88](https://github.com/bfren/rivendell/issues/88)).
- `./rv check` ends by saying whether everything works, and tells warnings and what it couldn't check from real problems ([#88](https://github.com/bfren/rivendell/issues/88)).
- The helper works in any folder, and in one without Rivendell's files it says how to find the right one ([#88](https://github.com/bfren/rivendell/issues/88)).
- How to set a zone up at each provider is now on its **Settings** page, under the settings, with a green tick once the provider is up to date. The zone's page says when a provider needs setting up or was refused ([#94](https://github.com/bfren/rivendell/issues/94)).
- Every copy icon is faint until it is pointed at, also in the steps for a provider, and has no background ([#89](https://github.com/bfren/rivendell/issues/89)).
- A record's full name is copied without its final dot ([#89](https://github.com/bfren/rivendell/issues/89)).

### Fixed

- `./rv check` no longer takes home for the remote if there is a `.env`, and so says that the tunnel is down when it isn't ([#88](https://github.com/bfren/rivendell/issues/88)).
- The logo no longer flickers when a page loads, because it is in the page and not in a file of its own ([#95](https://github.com/bfren/rivendell/issues/95)).

## [0.2.0] - 2026-12-23

### Added

- `./rv`, a helper from the new `rivendell-setup` image, makes the keys and settings of each machine. `./rv check` says what is wrong with a running system, such as a blocked port or a wrong key, and what to do about it ([#65](https://github.com/bfren/rivendell/issues/65)).
- Hetzner and Hurricane Electric can be chosen from a list, with nothing to fill in. A zone's page shows how to set it up at each of its providers, with what to paste there ([#69](https://github.com/bfren/rivendell/issues/69)).
- Buttons copy a record's short name, full name or data, and a whole zone file ([#70](https://github.com/bfren/rivendell/issues/70)).
- The menu shows who is logged in, and folds behind a button on a narrow screen ([#72](https://github.com/bfren/rivendell/issues/72)).
- A popup says when a change is being saved, when it is saved, or why it wasn't. The page can't be changed while it is being saved ([#81](https://github.com/bfren/rivendell/issues/81)).
- A zone's page says why home BIND last refused a provider, such as for a wrong key name or secret, and what to do about it. This needs the `bfren/bind` 1.1 image and the new `named.conf`, which are both in `deploy/` ([#76](https://github.com/bfren/rivendell/issues/76)).
- A button on a zone's page makes a new key for it at a provider, such as after a leak ([#69](https://github.com/bfren/rivendell/issues/69)).

### Changed

- Choices such as the TTL are styled lists ([#82](https://github.com/bfren/rivendell/issues/82)).
- Deleting a record asks in a dialog that shows its data. Icon buttons have tooltips, and boxes for long text grow to fit it ([#83](https://github.com/bfren/rivendell/issues/83)).
- The browser loads each page itself, so it shows its own progress ([#68](https://github.com/bfren/rivendell/issues/68)).
- Editing, saving or deleting a record no longer moves the page. The form opens in the record's own row, one at a time ([#75](https://github.com/bfren/rivendell/issues/75)).
- A zone's status box closes to its header when everything is up to date ([#73](https://github.com/bfren/rivendell/issues/73)).
- A request with no user gets a page that says what to do, without a menu that doesn't work ([#66](https://github.com/bfren/rivendell/issues/66)).
- A provider's transfer and notify addresses can be left empty if they are the same as its nameserver addresses, and each list says to put one on each line ([#67](https://github.com/bfren/rivendell/issues/67)).
- Rivendell makes a TSIG key for each zone at each provider, and keeps those that are already in `v/keys`. The secrets are now in the database, which only the app's user can read, so keep its backups safe ([#69](https://github.com/bfren/rivendell/issues/69)).
- **Breaking:** Everything on each machine is now in `/data/rivendell`, `deploy/home/` is now `deploy/primary/`, and both `compose.yml` files are now `docker-compose.yml`. There are no steps for moving from 0.1.0, so set up both machines again with [deploy/README.md](deploy/README.md) ([#65](https://github.com/bfren/rivendell/issues/65)).
- The files in `deploy/` and the docs use generic names: the machine that runs the relay is "the remote", not galadriel, and the Caddy example uses `rivendell.example.com` ([#65](https://github.com/bfren/rivendell/issues/65)).
- The providers' addresses are only in `SECONDARIES` on the remote, not at home as well ([#65](https://github.com/bfren/rivendell/issues/65)).
- The relay's check that home answers no longer needs a zone, so `CANARY_ZONE` is gone ([#65](https://github.com/bfren/rivendell/issues/65)).
- The status checks ask the providers directly, and not through the tunnel ([#65](https://github.com/bfren/rivendell/issues/65)).
- The deploy steps use [bfren/caddy-proxy](https://github.com/bfren/docker-caddy-proxy) 2.1 with a password login. `deploy/proxy/` has what to add to use Authentik, or Caddy itself ([#65](https://github.com/bfren/rivendell/issues/65)).

## [0.1.0] - 2026-12-22

The first release. Versions before 1.0 may change without notice. It runs on Merlin 1.0.0-rc.4 and Wrap 3.0.0-rc.4, and v1 follows once a real domain has run on it for a week.

### Added

- Zones and their A, AAAA, CNAME, MX, TXT, SRV and CAA records can be added, edited and removed. Every change is checked against the zone rules, and each problem is shown beside its record and field (#4, #5, #16).
- A single background publisher checks each zone file and `zones.conf` with BIND's tools, swaps them in, saves a snapshot and tells BIND with `rndc`. If a step fails, the database, the files and BIND still agree (#6, #11).
- Zones, records, providers and snapshots are kept in SQLite, whose migrations run at start-up (#10).
- Providers can be listed, added and edited. Each must have a TSIG key, and changing one publishes every zone that uses it again (#13, #16, #41).
- A zone can be imported from a pasted zone file or AXFR output, with a preview of the records and of what was left out or changed (#17).
- Each zone has a history page that lists every published version, shows its zone file, and can restore its records (#18).
- The zones show whether home BIND and each provider serve the latest serial, and whether the registrar lists the right nameservers (#27).
- Records marked DDNS follow home's IPv4 address, which the app asks the relay for every minute (#37).
- Every request needs the proxy's user header, except `/healthz`, and changes sent from other sites are refused. Every failure a page shows is also logged (#16, #47, #50).
- When there are no providers or zones, the zones and providers pages say what to do next (#56).
- A logo and favicon, with Inter for text and Outfit for headings, vendored and pinned (#53).
- A Native AOT container image on `bfren/alpine-s6`, which runs the app as `www` (UID 1000) and lets BIND write signed zones in the shared `zones/` folder (#22, #28, #29).
- When the app stops, it also stops any of BIND's tools that it is running (#55).
- `deploy/` has the files to run the relay on galadriel, and WireGuard, BIND (`quay.io/bfren/bind:1.0`) and the app at home (#34, #36, #45). See [deploy/README.md](deploy/README.md).
- Publishing a release builds the `rivendell`, `rivendell-relay` and `rivendell-tunnel` images for amd64 and arm64, and pushes them to Quay.io and Docker Hub. The compose files in `deploy/` use them, pinned to the version (#61).

[Unreleased]: https://github.com/bfren/rivendell/compare/v0.12.0...HEAD
[0.12.0]: https://github.com/bfren/rivendell/compare/v0.11.5...v0.12.0
[0.11.5]: https://github.com/bfren/rivendell/compare/v0.11.4...v0.11.5
[0.11.4]: https://github.com/bfren/rivendell/compare/v0.11.3...v0.11.4
[0.11.3]: https://github.com/bfren/rivendell/compare/v0.11.2...v0.11.3
[0.11.2]: https://github.com/bfren/rivendell/compare/v0.11.1...v0.11.2
[0.11.1]: https://github.com/bfren/rivendell/compare/v0.11.0...v0.11.1
[0.11.0]: https://github.com/bfren/rivendell/compare/v0.10.1...v0.11.0
[0.10.1]: https://github.com/bfren/rivendell/compare/v0.10.0...v0.10.1
[0.10.0]: https://github.com/bfren/rivendell/compare/v0.9.0...v0.10.0
[0.9.0]: https://github.com/bfren/rivendell/compare/v0.8.0...v0.9.0
[0.8.0]: https://github.com/bfren/rivendell/compare/v0.7.1...v0.8.0
[0.7.1]: https://github.com/bfren/rivendell/compare/v0.7.0...v0.7.1
[0.7.0]: https://github.com/bfren/rivendell/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/bfren/rivendell/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/bfren/rivendell/compare/v0.4.1...v0.5.0
[0.4.1]: https://github.com/bfren/rivendell/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/bfren/rivendell/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/bfren/rivendell/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/bfren/rivendell/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/bfren/rivendell/releases/tag/v0.1.0
