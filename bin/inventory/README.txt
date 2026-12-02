README

Folders and items which will appear in the standard common library for all
avatars can be configured here.  The root folder (named by LibraryName in the
[Library] section of Halcyon.toml, and library_name in UserServer_Config.xml) is
hardcoded, but you can add your own configuration of folders and
items directly beneath this, in addition to (or instead of) the contents of the 
default Halcyon library.

To add a new library, edit Libraries.xml.  The entry in here needs to point to
two further xml files, one which details your library inventory folders and another
which details your library inventory items.  Each inventory item will need to be
associated with an asset.  Assets are configured separately in the bin/assets
directory.

If you are running in grid mode, any library you add must be present in both 
your grid servers installation and in
every region installation, otherwise library items will fail in the regions
where the inventory configuration is not present.  The reasons for this are historical
and will probably be lifted in a future revision.

The folder a new account is dressed in is a folder of this library: InitialOutfitsLibrary holds "Initial Outfits/Default"
(the setting [Library] default_outfit names the folder; docs/inventory/new-accounts.md says what an outfit folder holds). Its items
carry their wearable type in a "flags" key. The shipped items file is GENERATED (tools/Halcyon.StarterOutfit, from deploy/starter-outfit/outfit.toml, with the assets in
bin/assets/StarterOutfitAssetSet; docs/starter-outfit.md): change the parameter file and run "mise run starter-outfit:build" rather than editing it.

Files in the attic directory are currently unused.
