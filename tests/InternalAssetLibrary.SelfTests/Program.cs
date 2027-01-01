if (args is ["--recycle-actor", var recycleOutput]) return await RecycleActorSelfTests.RunAsync(recycleOutput);
if (args is ["--completed-download-reuse", var reuseOutput])
    return await CloudFileTransferServiceSelfTests.CompletedPathsSurviveRestartAsync(reuseOutput);
if (args is ["--audio-category-query", var audioOutput]) return await AudioCategoryQuerySelfTests.RunAsync(audioOutput);
if (args is ["--local-system-files", var localOutput]) return await LocalSystemFileDiscoverySelfTests.RunAsync(localOutput);
if (args is ["--local-system-files", var localOutputWithFolder, var localOwnerFolder])
    return await LocalSystemFileDiscoverySelfTests.RunAsync(localOutputWithFolder, localOwnerFolder);
if (args is ["--lut-recycle-client", var lutOutput]) return await LutRecycleClientSelfTests.RunAsync(lutOutput);
if (args is ["--cos-cost-safety"]) return await CosCostSafetySelfTests.RunAsync();
if (args is ["--cos-cost-safety", var client]) return await CosCostSafetySelfTests.RunAsync(client);
if (args is ["--verify-client-manifest", var path])
{
    ClientUpdateDeliverySelfTests.VerifyPublishedManifest(path);
    return 0;
}
if (args is ["--release121"])
{
    return await Release121SelfTests.RunAsync();
}
return SelfTestSuite.Run();
