using Gamelist_Manager.Models;
using System.Collections.Generic;

namespace Gamelist_Manager.Classes.Helpers
{
    public static class ScraperParametersHelper
    {
        public static ScraperParameters Clone(this ScraperParameters source)
        {
            var clone = source.ShallowClone();

            clone.SSRegions = source.SSRegions != null ? new List<string>(source.SSRegions) : null;
            clone.ElementsToScrape = source.ElementsToScrape != null ? new List<string>(source.ElementsToScrape) : null;
            clone.MediaPaths = source.MediaPaths != null ? new Dictionary<string, string>(source.MediaPaths) : null;
            clone.MediaSuffixes = source.MediaSuffixes != null ? new Dictionary<string, (string, bool)>(source.MediaSuffixes) : null;
            // Both media caches are populated before workers start. Keep each worker's
            // map independent, but share the read-only lists used as search index keys.
            clone.EmuMoviesMediaLists = new(source.EmuMoviesMediaLists, source.EmuMoviesMediaLists.Comparer);

            return clone;
        }
    }
}