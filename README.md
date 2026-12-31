# Schedule I em Português (Brasil) + S1 Co-op Talk

Play [Schedule I](https://store.steampowered.com/app/3164500/Schedule_I/) in Brazilian Portuguese, with better co-op. Unofficial fan mods, not affiliated with TVGS.

## Instalar / Install

Abra o **PowerShell** (tecla Windows, digite `powershell`, Enter), cole este comando e aperte Enter:

Open **PowerShell** (Windows key, type `powershell`, Enter), paste this command and press Enter:

```powershell
irm https://github.com/CoolFreeze23/schedule1-ptbr-coop/releases/latest/download/install.ps1 | iex
```

Ele acha o jogo, instala o que falta e abre o jogo sozinho. A primeira abertura demora alguns minutos e parece travada: é normal, não feche. Para atualizar, rode o mesmo comando. Todos os jogadores precisam instalar.

It finds the game, installs what is missing and starts the game. The first launch takes a few minutes and looks frozen: this is normal, do not close it. Run the same command to update. Every player needs it installed.

Seus saves não são alterados. A cópia do save que o mod oferece vira um save novo, num espaço vazio, e só se vocês pedirem.

Your saves are not changed. The save copy the mod offers becomes a new save in an empty slot, and only if you ask for it.

## O que vem no pacote / What you get

**Portuguese translation**
- Menus, dialogue, items, mixes and hints, written to feel native, with the jokes adapted. Works on top of the game's official Portuguese: this wording is used first and the official text fills in the rest
- 184 signs, labels, posters, shirts and graffiti redone in Portuguese to match the originals, plus 40 solid 3D signs (stores, gas stations, delivery vans, the casino) rebuilt with the same lettering and night lights
- Short NPC voice lines in Brazilian Portuguese, synthesized with Chatterbox from invented character voices
- R$, 24-hour clock and metric units
- Follows the game's own language setting. Pick another language and the text and signs switch back live

**Co-op**

Hold `G` (controller: the View/Select button) and point to open the quick menu. Most of what's below is in there, and it works with a controller too (only the chat and the `F8` history need a keyboard).

*Working together*
- Whoever accepts a deal owns it: a small badge on the HUD, journal, map and compass shows whose it is. Hand it over or take it with one button, and hide your partner's deals if they get in the way
- When one of you is answering a customer, the other phone says so. Answer once and it's answered for both, with a line that tells what was agreed. One button marks everything else as read
- **Dar item**: look at your partner and hold the interact button to hand over an item or cash. `/grana 500` in chat still works
- Help at a station: put things in or take the finished ones out while your partner is working on it
- **Caderno**, the shared notebook:
  - *Serviços*: finished mixes and ovens, plants ready, dealers with cash to collect, workers who stopped. Say "Eu vou" and your partner sees it
  - *Compras*: one shopping list for both. It ticks itself off when you buy
  - *Registro*: who took what from which shelf
  - *Álbum*: your photos, wanted posters and diary pages
  - *Cópia do save*: the host sends a copy of the world to the other player, so either of you can host. It goes into an empty save slot and never replaces anything. Only works with just the two of you in the game
- **Bora dormir?** shows what the night will cost first, then asks your partner. **Volto já** lets the other one sleep when you have to step away

*Just for fun*
- Quick messages, gestures and dancing together
- **Tirar foto**: free camera with a countdown so both of you fit in. Hang the good ones on your wall
- **Desenho e palpite**: one paints on a wall, the other guesses
- **Pong pra dois**
- **Desafio**: most deals, most cash or a race. Loser pays up or wears the silly hat
- **Mistura surpresa**: give your partner a mystery mix and let them guess the effects
- **Presente**: hide something in a dead drop with a clue
- **Rádio**: the passenger picks the music, and can hold the handbrake button to make a parked car bounce to it
- Get arrested and your partner gets the wanted poster

*Always on*
- See what your partner hears on calls and in NPC conversations
- A colored icon for each player on the compass and side panel, with distance, area and activity
- `Y` chat, `F7` ping, `Shift+F7` call for help, `F8` conversation history
- Alerts for players waiting at the bed, police chases, arrests, knockouts, joins and leaves
- An end-of-day sales scoreboard
- Repairs for missing or moved items and stuck management menus, automatically or with `/sync`, which also re-sends rank, regions, NPCs, phone conversations, deliveries and storage contents

Don't want something? Most of the new features have their own on/off switch under `[S1CoopTalk]` in `UserData\MelonPreferences.cfg`.

**Co-op bug fixes**
- A player who crashes or times out keeps what they were carrying
- A player leaving no longer throws others out of their vehicles, removes ownership of driven cars, or leaves a car stuck as occupied
- A save made while someone is joining can no longer blank their inventory
- Two players using one storage slot no longer duplicate or destroy items
- Dragging a stack no longer duplicates items if someone else takes from it mid-drag
- Joining no longer re-sends every station's settings to everyone, which could overwrite edits in progress
- A dealer's recommendation now reaches players who join later
- An NPC no longer stays locked when the player talking to it disconnects
- Delivery vans come back if the message showing them was lost
- A mixing station built while the other player is far away keeps counting on both PCs, so its mix gets done
- A second mix can no longer destroy a running one, and a finished mix is no longer deleted when the output slot is full
- Employees no longer delete a carried stack when they arrive at a full destination
- Losing the host while loading returns to the main menu instead of hanging, and guests no longer hang on "Waiting for host..." after sleeping

Keys can be changed in the same `UserData\MelonPreferences.cfg`.

## Problemas / Troubleshooting

- **Antivirus warning:** MelonLoader works by adding `version.dll` to the game folder, which some antivirus programs flag. It is required for the mods to load.
- **Some text is in English after a game update:** this version was made for game version 0.4.9f5. New text stays in English until the mod is updated.
- **Lobby:** since 0.4.9 the game only lets Steam friends of the host join.
- **Co-op problems:** send `UserData\S1CoopTalk_sync.log` from the game folder when reporting an issue. Every player needs the same version.
- **Trouble with items in co-op:** set `ItemRepairs = false` under `[S1CoopTalk]` in `UserData\MelonPreferences.cfg` for every player to turn off the item fixes.

## Remover / Uninstall

```powershell
& ([scriptblock]::Create((irm https://github.com/CoolFreeze23/schedule1-ptbr-coop/releases/latest/download/install.ps1))) -Uninstall
```

Your saves stay, and so do your co-op photos and notes (`UserData\S1CoopTalk` in the game folder). Delete that folder yourself if you don't want them.

## Building from source

Needs the .NET SDK and the game with MelonLoader installed and launched once. `shared/Game.props` assumes the default Steam path; change `GameDir` if yours differs.

```powershell
dotnet build S1PortuguesBR -c Release
dotnet build S1CoopTalk -c Release
```

## Credits

Built on [MelonLoader](https://github.com/LavaGang/MelonLoader) (Apache-2.0). Voices made with [Chatterbox](https://github.com/resemble-ai/chatterbox) (MIT). Schedule I and its assets belong to TVGS.
