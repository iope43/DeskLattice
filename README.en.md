<p align="center">
  <img src="docs/images/desk-lattice.png" width="76" alt="">
</p>

<h1 align="center">DeskLattice</h1>

<p align="center">
  Windows desktop icon organizer with automatic grouping, quick search and three layouts.<br>
  <sub>Windows x64 · Preview · MIT</sub>
</p>

<p align="center">
  <a href="README.md">简体中文</a> · <strong>English</strong>
</p>

<p align="center">
  <a href="https://github.com/iope43/DeskLattice/releases">Download preview</a>　 /　 <a href="#start">Get started</a>　 /　 <a href="#layouts">Layouts</a>　 /　 <a href="#media">Music and lyrics</a>　 /　 <a href="#restore">Restore your desktop</a>
</p>

![Right Sidebar with the clock and weather in the top left and music, search, and app categories on the right](docs/images/sidebar.png)

**Organizing icons leaves file names and locations unchanged.** Restore the original Windows icons at any time from the tray menu.

> DeskLattice was developed with help from GPT Astra and Gemini Neno. This preview may contain bugs. Use it with care. Report issues on [GitHub](https://github.com/iope43/DeskLattice/issues) with your app and Windows versions and steps to reproduce the problem. Omit personal information and API keys.

<a id="start"></a>

## Get started

Open [Releases](https://github.com/iope43/DeskLattice/releases) and expand **Assets** to choose an edition.

| Edition | File | How to run |
| --- | --- | --- |
| Installer | `Setup` · `.exe` | Run the installer and follow the prompts. |
| Portable | `Portable` · `.zip` | Extract the entire archive to a folder you plan to keep. Run `DeskLattice.exe`. |

The `Source code` archives are for [building from source](#build). Preview files marked `unsigned` have no digital signature. Check the source of the download and compare its SHA-256 hash with the entry in `SHA256SUMS.txt` before running it.

1. **Review your icons.** On first launch, check the suggested categories. Assign any unrecognized items in the Inbox to a category.
2. **Choose how to display them.** Select **Apply & Take Over Desktop** to hide the original Windows icons, or **Keep Native Desktop** to leave them visible.
3. **Find an app or file.** Press <kbd>Alt</kbd> + <kbd>Space</kbd>, type a name, select a result with the arrow keys, and press <kbd>Enter</kbd>. If another app uses the shortcut, click the DeskLattice icon in the system tray.

<details>
<summary>Display languages and shortcuts</summary>

Right-click the tray icon and open **Settings → General** to change the display language, search shortcut, or sign-in options. The interface supports English, Simplified and Traditional Chinese, Japanese, Korean, German, French, Spanish, Brazilian Portuguese, and Russian.

</details>

<a id="layouts"></a>

## Desktop layouts

Open **Desktop Layout** from the tray menu. The default **Right Sidebar** uses tabs to switch categories. As of preview.22, you can drag the player independently or snap it to the icon panel. Right-click the player and choose **Reset Player Position** to move it back.

| Three Columns | Free Zones |
| :--- | :--- |
| [![Three Columns layout](docs/images/columns.png)](docs/images/columns.png) | [![Free Zones layout](docs/images/free.png)](docs/images/free.png) |
| Keep pinned icons on the left, favorites in the center, and the player and categories on the right. | Move and resize each group independently. Double-click its header to collapse or expand it. |

<sub>Captured in a Windows demo window using preview.23 components, the Chinese interface, and sample wallpaper, weather, and track data.</sub>

<details>
<summary>Watch the 15-second demo · Switch categories, find an app, and move the player</summary>

![Scripted demo of category switching, searching for Edge, and moving the player away from the sidebar and back](docs/images/demo.gif)

</details>

Save positions separately for each layout. Free Zones also remembers the size and collapsed state of each group. Loading a saved layout restores its color scheme across the desktop.

| Task | Where to find it |
| --- | --- |
| Sort new desktop items | Right-click the tray icon → Inbox |
| Review existing categories | Desktop Layout → Category Preview |
| Pin an app | Right-click an icon in a category → Add to Favorites |
| Launch a game with other tools | Right-click the game → Add Companion Tool. Select the game in Search and press <kbd>Ctrl</kbd> + <kbd>Enter</kbd>. |
| Change panel colors and borders | Right-click the tray icon → Appearance |

<details>
<summary>How categories and favorites work</summary>

DeskLattice suggests categories using shortcut targets, app names, publishers, installation paths, and file types. Scanning again preserves manual assignments.

Suggestions in Favorites use only launches from DeskLattice. They take into account launch counts over the past 7 and 30 days and the most recent launch. Pinned items take precedence. Turning off suggestions clears the statistics and keeps the current list.

</details>

<a id="media"></a>

## Music and lyrics

In Right Sidebar or Three Columns, enable the player under **Widgets** in the tray menu. Right-click the player to follow the active app or select a specific one.

When DeskLattice detects a supported client such as Spotify, NetEase Cloud Music, or QQ Music, right-click the player and choose **Lyrics** to read, rematch, or search for lyrics.

| Menu | Options |
| --- | --- |
| Lyrics Source | Connect a local LRC folder, select online sources, and adjust source priority and match quality. |
| Translation | Choose a service and target language, retranslate a track, or manage cached translations. |
| Timing | Shift lyrics in 0.5-second steps or enable strict synchronization. |
| Manage Lyrics | Import lyrics or translations, export bilingual LRC files, open the lyrics folder, or reload lyrics. |

If a player does not report its position, DeskLattice can estimate it. Seeking may put the lyrics out of sync. With **Strict SMTC Sync Only** enabled, you can still read the full text when timing information is unavailable.

<details>
<summary>Sources, translation services, and caching</summary>

Online sources are off by default and must be enabled manually. They include LRCLIB, Musixmatch, NetEase Cloud Music, QQ Music, and Kugou, and you can also configure a custom source. Musixmatch requires an API key. Availability and lyric formats vary by provider. Third-party lyric endpoints are provided strictly for personal study and local desktop display; DeskLattice does not download audio or redistribute lyrics from its own servers. All lyric copyrights belong to their respective owners and platforms—please contact the maintainer if any source should be removed.

Under **Translation → Auto-Translate**, choose a target language or follow the display language.

- **Local translation** requires a running [LibreTranslate](https://docs.libretranslate.com/guides/installation/) service and models for the source and target languages. The default endpoint is `http://127.0.0.1:5000`.
- **Online translation** supports DeepSeek, Qwen, OpenAI, Gemini, and custom OpenAI-compatible endpoints. Configure your provider before use. API charges may apply.
- **Cached translations** are stored locally by track and target language. DeskLattice can reuse them across sessions. Select **Retranslate** to request a new translation.

</details>

<a id="restore"></a>

## Restore your desktop and upgrade

Right-click the tray icon and select **Restore Native Desktop** to show the original Windows icons. To close the app, choose **Exit DeskLattice**.

<details>
<summary>Icons are still hidden after an unexpected exit</summary>

A separate recovery process attempts to restore the icons. If they remain hidden, open PowerShell in the application folder and run the following command.

```powershell
.\DeskLattice.exe --restore-native
```

You can also right-click an empty area of the Windows desktop and check **View → Show desktop icons**.

</details>

Before upgrading, back up `%APPDATA%\DeskFlow`, disable launch at sign-in in the old version, restore the Windows desktop, and exit the app. For portable upgrades, extract the new version to a separate folder and enable launch at sign-in there if needed. DeskFlow and DeskLattice share layout and recovery files. Run only one at a time.

## Data and privacy

- **Desktop data.** Layouts and launch logs are in `%APPDATA%\DeskFlow`. The icon cache is in `%LOCALAPPDATA%\DeskFlow`. Shortcut cleanup sends selected shortcuts to the Recycle Bin only after confirmation.
- **Weather.** Automatic location is off by default. When enabled, DeskLattice uses recent Windows location data, excludes IP-only results, and rounds coordinates to 0.05°. City searches and forecasts may send a city name or coordinates to [Open-Meteo](https://open-meteo.com/) or [wttr.in](https://wttr.in/).
- **Lyrics and translation.** Online searches send track details such as title and artist. Online translation sends untranslated text, including text from local LRC files, to the selected provider. Only submit content you have permission to share. Windows encrypts saved translation keys locally. Lyrics and translations are cached in `Cache` and `TranslationCache` under `%LOCALAPPDATA%\DeskLattice\Lyrics`.

<a id="build"></a>

## Build from source

DeskLattice uses C#, WPF, and .NET 10. Install the .NET 10 SDK on Windows x64 and run these commands from the repository root.

```powershell
dotnet build DeskFlow.sln -c Release
dotnet run --project tests/DeskFlow.Checks -c Release -- --skip-live-media
```

The checks read the local desktop directory and existing layouts. A separate test account is recommended. See the [release guide](RELEASING.md) (in Chinese) for UI tests, packaging, and signature verification.

## License and credits

The code is available under the [MIT License](LICENSE). The offline place index uses [GeoNames](https://www.geonames.org/export/) [data for China](https://download.geonames.org/export/dump/CN.zip) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The index filters administrative seats, associates them with prefecture names, and rounds coordinates. Third-party icons and trademarks in the examples belong to their respective owners.
