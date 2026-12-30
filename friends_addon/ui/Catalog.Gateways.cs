// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher;

sealed partial class FriendsPage
{
    async Task<bool> TryDownloadGatewayListing(CatalogReleaseRow release, string gameId, CancellationToken ct)
    {
        var profile = GatewayListing.Load(Path.Combine(CatalogFolder, "config", "hosters.json"));
        var plans = new Dictionary<ArchivePart[], ListingPlan>();
        var groups = new List<(CatalogReleaseRow Source, ArchivePart[] Files)>();
        async Task<IReadOnlyList<ListingPlan>> ReadPlans(CatalogReleaseRow row, CancellationToken token)
        {
            if (!Uri.TryCreate(row.SourceUrl, UriKind.Absolute, out var source) || !profile.MatchesSource(source))
                return Array.Empty<ListingPlan>();
            var gateways = await FeedFetcher.FindGatewayListingsAsync(source, profile, token);
            var candidates = new List<Uri>();
            foreach (var gateway in gateways)
                candidates.AddRange(await DownloadConfirmation.ReadGatewayListingAsync(_h.Window, profile, gateway, token));
            var local = profile.GroupNamedCandidates(candidates);
            if (!string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_PROVIDER_UNION"), "on",
                    StringComparison.OrdinalIgnoreCase)) return local;
            var options = local.ToList();
            foreach (var primary in local)
            foreach (var peer in local)
            {
                // A shared post title alone is not independent evidence of provider identity.
                var left = new ListingIdentity(primary.Files[0].Part.Set.Replace('_', ' '));
                var right = new ListingIdentity(peer.Files[0].Part.Set.Replace('_', ' '));
                var titleVersion = new ListingIdentity(row.Title).Version ?? new ListingIdentity(row.Version ?? "").Version;
                if (titleVersion != null && !titleVersion.Equals(left.Version, StringComparison.OrdinalIgnoreCase)) continue;
                if (primary.Combine(left, peer, right) is { } combined) options.Add(combined);
            }
            return options;
        }
        using var discovery = CancellationTokenSource.CreateLinkedTokenSource(ct);
        discovery.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            foreach (var row in Versions(release))
            {
                foreach (var plan in await ReadPlans(row, discovery.Token))
                {
                    var files = plan.Files.Select(file => file.Part).ToArray();
                    if (groups.Any(group => group.Files.SequenceEqual(files))) continue;
                    plans.Add(files, plan);
                    groups.Add((row, files));
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException) { }
        ct.ThrowIfCancellationRequested();
        if (groups.Count == 0 || _disposed) return false;

        int? missingVolume = null;
        bool rediscovered = false;
        while (true)
        {
            var choice = PickDownload(_h.Window, groups, previous: null, listingPlans: plans, missingVolume: missingVolume);
            if (choice == null) return true;
            var planForChoice = groups.Where(group => group.Source == choice.Source &&
                group.Files.SequenceEqual(choice.Files)).Select(group => plans[group.Files]).FirstOrDefault();
            var ui = TaskScheduler.FromCurrentSynchronizationContext();
            async Task Confirm(ArchivePart part, string target, CancellationToken token, Func<long, long, bool> report)
            {
                var partPlan = planForChoice?.Files.FirstOrDefault(file => file.Part.Name == part.Name);
                var links = new List<Uri>((partPlan?.Alternates ?? Array.Empty<Uri>()).Prepend(part.Link));
                var seen = links.Select(link => link.AbsoluteUri).ToHashSet(StringComparer.Ordinal);
                var timer = Stopwatch.StartNew();
                for (int i = 0; i < links.Count; i++)
                {
                    var budget = TimeSpan.FromSeconds(90) - timer.Elapsed;
                    if (budget <= TimeSpan.Zero) break;
                    try
                    {
                        await DownloadConfirmation.ShowAsync(_h.Window, part with { Link = links[i] }, target, token, report,
                            resolutionBudget: budget);
                        return;
                    }
                    catch (DownloadConfirmation.ProviderUnavailable)
                    {
                        File.Delete(target);
                    }
                    budget = TimeSpan.FromSeconds(90) - timer.Elapsed;
                    if (i + 1 < links.Count || rediscovered || choice.Source == null || budget <= TimeSpan.Zero) continue;
                    rediscovered = true;
                    using var refresh = CancellationTokenSource.CreateLinkedTokenSource(token);
                    refresh.CancelAfter(budget);
                    try
                    {
                        var updated = await ReadPlans(choice.Source, refresh.Token);
                        var replacements = updated.SelectMany(plan => plan.Files).Where(file =>
                            file.Part.Link.IdnHost == part.Link.IdnHost && file.Part.Number == part.Number &&
                            file.Part.Set.Equals(part.Set, StringComparison.OrdinalIgnoreCase) &&
                            file.Part.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase));
                        links.AddRange(replacements.SelectMany(file => file.Alternates.Prepend(file.Part.Link))
                            .Where(link => seen.Add(link.AbsoluteUri)));
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException) { }
                }
                throw new DownloadConfirmation.ProviderUnavailable();
            }
            try
            {
                string folder = await CatalogSync.DownloadPartsAsync(TryGetCatalogStore(), gameId, release.DisplayTitle,
                    CatalogCoverEntry(release).Cover, choice.Files, choice.Unpack, DownloadFolder(), ct: ct, batchConfirmed: true,
                    confirm: planForChoice == null ? null : (part, target, token, report) =>
                        Task.Factory.StartNew(() => Confirm(part, target, token, report),
                            token, TaskCreationOptions.None, ui).Unwrap(), listing: planForChoice);
                _failedDownload = "";
                _note = (planForChoice?.CoverageWarning is string warning ? warning + " · " : "") +
                    "Downloaded " + release.DisplayTitle + " to " + folder;
            }
            catch (InvalidDataException ex) when (ex.Data["MissingVolume"] is int number)
            {
                missingVolume = number;
                groups = groups.Where(g => g.Source == choice.Source &&
                    g.Files[0].Set.Equals(choice.Files[0].Set, StringComparison.OrdinalIgnoreCase) &&
                    g.Files.Any(p => p.Number == number) && !g.Files.SequenceEqual(choice.Files)).ToList();
                continue;
            }
            catch (Exception ex) when (ex is DownloadConfirmation.ProviderUnavailable or DownloadConfirmation.ChangeProvider)
            {
                _note = "The host could not provide a part. Choose another source.";
                ChooseVersion(release);
            }
            return true;
        }
    }
}
