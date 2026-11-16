using System;
using System.IO;
using Chattel;
using InWorldz.Data.Assets.Stratus;

var directory = Directory.CreateTempSubdirectory("chattel-example-");
try
{
    var config = new ChattelConfiguration(directory.FullName);
    var writer = new ChattelWriter(config);
    var reader = new ChattelReader(config);
    var asset = new StratusAsset
    {
        Id = Guid.NewGuid(), Name = "example", Description = "local asset",
        CreateTime = DateTime.UtcNow, Data = new byte[] { 1, 2, 3 }
    };

    await writer.PutAssetAsync(asset);
    var loaded = await reader.GetAssetAsync(asset.Id);
    if (loaded == null || !asset.Equals(loaded)) throw new InvalidOperationException("Round trip failed.");
    Console.WriteLine($"Read {loaded.Data?.Length ?? 0} bytes");

    // Compatibility callback runs on the calling thread and can block it.
    reader.GetAssetAsync(asset.Id, result => Console.WriteLine(result?.Name));
}
finally
{
    directory.Delete(true);
}
