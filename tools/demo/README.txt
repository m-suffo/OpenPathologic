OpenPathologic, demo of the Bachelor's day 1
============================================

What it is
  A fan-made reimplementation of Pathologic Classic HD, still in progress. It
  is not a product of Ice-Pick Lodge or its publishers. It has nothing of the
  original game: it uses the files of your own copy.

What you need
  - 64-bit Windows 10 or 11. On the "N" editions, the Media Feature Pack.
  - Pathologic Classic HD installed. It is tested with the GOG version (1.0.3);
    the Steam one is not tested.
  - A graphics card with Vulkan, 4 GB of free memory for the first start and
    1 GB of disk.
  - Nothing else to install, and no administrator rights.

How to open it
  1. Extract the whole zip anywhere you like.
  2. Open OpenPathologic.exe. Windows may warn that it does not know the
     author: the program is not signed.
  3. The first time it looks for your game (or asks for its folder) and
     prepares the scripts. It takes about a minute. After that it opens at once.

  The "files" folder has what the demo needs to run: leave it there.
  To choose another copy of the game: OpenPathologic.exe --ask

Keys (you can change them in the options)
  W A S D or arrows  walk             Shift    run
  Ctrl               crouch           Space    jump
  E                  use, talk        F        lantern
  Left click         attack           Right click  alternative attack
  Tab                put weapon away  R        reload
  I  inventory       M  map           Q  diary         L  messages
  P or C  status     T  adherents     V  plague detector
  F5 save            F8 or F9 load    Escape  menu

Bigger interface (optional)
  At 1080p the original windows look small. The mod "1080p remastered HUD"
  makes them bigger, and the demo uses it if it is installed in your copy:
    https://www.nexusmods.com/pathologicclassichd/mods/6

If something fails
  Please send these files, if they are there, and say what you were doing:
    %LOCALAPPDATA%\OpenPathologic\game.log
    %LOCALAPPDATA%\OpenPathologic\import-error.log
  They are text, and may hold your Windows user name in the paths. Do not send
  the "game" folder: it has content of the original.

How to remove it
  Delete this folder and these two:
    %LOCALAPPDATA%\OpenPathologic                      (what was prepared)
    %APPDATA%\Godot\app_userdata\OpenPathologic        (saves and options)
  It does not touch the registry or the folder of the original game.

Licences of what it carries: folder "files\licences".
