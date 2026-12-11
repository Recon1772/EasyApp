# Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or
the person installing or operating it.

EasyStart and EasyFile have no telemetry, accounts or ads, and send nothing to the project's maintainer.

## What can go online

These need *Allow network features*, which is off by default. As with any connection, the other side sees your IP
address.

| Feature | Connects to | What is sent |
|---|---|---|
| Weather widget (you type a city) | [Open-Meteo](https://open-meteo.com/en/terms) | The city name, then its coordinates |
| Update check (a separate switch, also off by default) | [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement) | A request for this project's releases: once a day, and when you check by hand |
| SFTP, FTP and FTPS in EasyFile | The server you enter | Your sign-in for that server and the files you transfer |

These work without that switch, and only when you use them:

- Web searches, links and web pins open in your browser, which sends them to the site.
- Network shares and cloud folders such as OneDrive are reached through Windows.
- Commands you run, and plugins you install and approve, can go online by themselves.

## What stays on your PC

Settings, notes, clipboard history (encrypted with Windows DPAPI), search history and logs are saved in your user
profile, or in the `Data` folder of a portable copy. [Uninstall](README.md#uninstall) says how to remove them.

Text expansion and the Windows key use keyboard hooks. Nothing you type is saved or sent by them; see
[What it changes on your PC](README.md#what-it-changes-on-your-pc).
