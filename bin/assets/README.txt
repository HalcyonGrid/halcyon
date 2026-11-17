README

Halcyon comes with a default asset set contained in the HalcyonAssetSet
directory.  You can also load up your own asset set to Halcyon on startup by
making a file entry in AssetSets.xml.  This file should point towards an XML
file which details the assets in your asset set.  The 
HalcyonAssetSet/HalcyonAssetSet.xml is a good template for the information 
required.

If you want your assets to show up in the standard inventory library for an
avatar, you will also need to add separate entries to the xml files in the
bin/inventory configuration directory.

If you've run the region before you'll need to remove the
AssetSets.xml.loaded file in order to get the server to load the changes up
to the asset server.
