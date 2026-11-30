# For Claude sessions

Before working on this mod, read the shared Schedule I fact base:
https://github.com/jwilmarth/schedule1_modding_notes (`FACTS.md`). Add what you confirm or disprove there.

Key rules from it that this mod follows: no Harmony hooks on game methods; guard every callback the game invokes;
`FindObjectsOfType` is slow (~50 ms), so cache; write mod state only when the game saves; test in a test save, not the
main world.
