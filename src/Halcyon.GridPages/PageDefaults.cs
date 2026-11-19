using System;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The pages a grid has with no file at all (brief 39 decision 4): a grid with no website toolkit has a splash, terms, about, help and a destination
    /// list without the operator writing anything. Every piece of text an operator or a resident chose (the grid's name, the contact, a region's name) is
    /// escaped where it is printed. The text is plain and neutral; the terms are a placeholder and say so.
    /// </summary>
    internal static class PageDefaults
    {
        public const string DefaultGridName = "this grid";

        public static string Name(GridPagesSettings settings)
        {
            return String.IsNullOrWhiteSpace(settings.GridName) ? DefaultGridName : settings.GridName.Trim();
        }

        private static string Links()
        {
            return "<ul>\n<li><a href=\"terms\">Terms of service</a></li>\n<li><a href=\"about\">About this grid</a></li>\n<li><a href=\"help\">Help</a></li>\n"
                + "<li><a href=\"status\">Grid status</a></li>\n<li><a href=\"destinations\">Destinations</a></li>\n</ul>";
        }

        public static string Title(string page, GridPagesSettings settings)
        {
            string grid = Name(settings);
            switch (page)
            {
                case PageNames.Splash: return "Welcome to " + grid;
                case PageNames.Terms: return "Terms of service - " + grid;
                case PageNames.About: return "About " + grid;
                case PageNames.Help: return "Help - " + grid;
                case PageNames.Destinations: return "Destinations - " + grid;
                default: return "Grid status - " + grid;
            }
        }

        public static string Splash(GridPagesSettings settings)
        {
            string grid = PageLayout.Encode(Name(settings));
            return "<h1>Welcome to " + grid + "</h1>\n"
                + "<p>This is the welcome page of " + grid + ", a virtual world. Sign in with your viewer to come in.</p>\n"
                + Links();
        }

        public static string Terms(GridPagesSettings settings)
        {
            string grid = PageLayout.Encode(Name(settings));
            return "<p class=\"notice\"><strong>Replace this page.</strong> The operator of " + grid + " has not published terms of service yet. "
                + "To publish them, put a file called <code>terms.html</code> in the grid pages content folder.</p>\n"
                + "<h1>Terms of service</h1>\n"
                + "<p>Until the operator publishes terms, please:</p>\n"
                + "<ul>\n<li>Treat other residents with respect: no harassment.</li>\n<li>Do not upload, create or share illegal content.</li>\n"
                + "<li>Content you create stays yours unless the operator says otherwise.</li>\n</ul>\n"
                + "<p class=\"note\">This text is a placeholder. It is not legal text and not a legal agreement.</p>";
        }

        public static string About(GridPagesSettings settings)
        {
            string grid = PageLayout.Encode(Name(settings));
            StringBuilder page = new StringBuilder("<h1>About " + grid + "</h1>\n");
            page.Append("<p>" + grid + " is a virtual world run on Halcyon, a free simulator for the Second Life viewer protocol.</p>\n");
            page.Append(HowToLogIn(settings));
            page.Append(Viewers());
            page.Append(Contact(settings));
            return page.ToString();
        }

        public static string Help(GridPagesSettings settings)
        {
            string grid = PageLayout.Encode(Name(settings));
            StringBuilder page = new StringBuilder("<h1>Help</h1>\n");
            page.Append("<p>Getting into " + grid + ":</p>\n<ol>\n<li>Install a viewer that works with this grid (below).</li>\n"
                + "<li>Add the grid to the viewer's grid list, using the login address below if there is one.</li>\n<li>Sign in with the name and password of your account.</li>\n</ol>\n");
            page.Append(HowToLogIn(settings));
            page.Append(Viewers());
            page.Append(Contact(settings));
            page.Append("<p>See also the <a href=\"status\">grid status</a>.</p>");
            return page.ToString();
        }

        private static string HowToLogIn(GridPagesSettings settings)
        {
            return String.IsNullOrWhiteSpace(settings.LoginUrl)
                ? String.Empty
                : "<p>The login address of this grid is <code>" + PageLayout.Encode(settings.LoginUrl) + "</code>.</p>\n";
        }

        private static string Viewers()
        {
            return "<p>Halcyon is tested with the Firestorm viewer (its OpenSim build) and Cool VL Viewer. Other viewers may work but are not supported.</p>\n";
        }

        private static string Contact(GridPagesSettings settings)
        {
            return String.IsNullOrWhiteSpace(settings.Contact)
                ? String.Empty
                : "<p>To ask the operator a question, contact: " + PageLayout.Encode(settings.Contact) + "</p>\n";
        }

        /// <summary>
        /// The registered regions as teleport links. <paramref name="regions"/> is <c>null</c> when the list could not be read (no database set, or it did not
        /// answer): the page then says it is not available and does not say why. A stopped region stays registered, so the page says "registered", never "open".
        /// </summary>
        public static string Destinations(IReadOnlyList<string> regions)
        {
            StringBuilder page = new StringBuilder("<h1>Regions in this grid</h1>\n");
            if (regions == null)
            {
                page.Append("<p>The list of regions is not available just now.</p>");
                return page.ToString();
            }

            if (regions.Count == 0)
            {
                page.Append("<p>No regions are registered yet.</p>");
                return page.ToString();
            }

            page.Append("<p>These regions are registered with the grid; a registered region may be offline.</p>\n<ul>\n");
            int shown = 0;
            foreach (string region in regions)
            {
                if (shown++ >= DestinationsFile.MaximumDefaultRegions)
                    break;
                page.Append("<li><a href=\"").Append(DestinationsFile.TeleportLink(region, 128, 128, 25)).Append("\">").Append(PageLayout.Encode(region)).Append("</a></li>\n");
            }

            page.Append("</ul>");
            return page.ToString();
        }

        public static string Destinations(IReadOnlyList<Destination> destinations)
        {
            StringBuilder page = new StringBuilder("<h1>Destinations</h1>\n");
            if (destinations.Count == 0)
            {
                page.Append("<p>No destinations are listed yet.</p>");
                return page.ToString();
            }

            page.Append("<ul>\n");
            foreach (Destination destination in destinations)
            {
                page.Append("<li><a href=\"").Append(DestinationsFile.TeleportLink(destination.Region, destination.X, destination.Y, destination.Z)).Append("\">")
                    .Append(PageLayout.Encode(destination.Name)).Append("</a>");
                if (!String.IsNullOrWhiteSpace(destination.Description))
                    page.Append("<br><span class=\"note\">").Append(PageLayout.Encode(destination.Description)).Append("</span>");
                page.Append("</li>\n");
            }

            page.Append("</ul>");
            return page.ToString();
        }

        /// <summary>What the registered-regions line starts with: the count is of the table, and a registered region may not be running.</summary>
        public const string RegionsLabel = "Registered regions: ";

        /// <summary>What the online line starts with: the count is of the agents the grid marks online, so it is approximate.</summary>
        public const string AgentsLabel = "Residents online: about ";

        /// <summary>The overall word of the status, as the page prints it.</summary>
        public static string StatusLine(string status)
        {
            string word = PageLayout.Encode(status);
            return "<p>The grid is <strong class=\"" + word + "\">" + word + "</strong>.</p>\n";
        }

        /// <summary>The operator's message, escaped, as the page prints it.</summary>
        public static string MessageLine(string message)
        {
            return "<p class=\"notice\">" + PageLayout.Encode(message) + "</p>\n";
        }

        /// <summary>One service's row of the status table: its configured name and <c>up</c> or <c>down</c>.</summary>
        public static string ServiceRow(ServiceStatus service)
        {
            string state = PageLayout.Encode(service.Status);
            return "<tr><td>" + PageLayout.Encode(service.Name) + "</td><td class=\"" + state + "\">" + state + "</td></tr>\n";
        }

        /// <summary>The registered-regions count, as the page prints it.</summary>
        public static string RegionsLine(long registered)
        {
            return "<p>" + RegionsLabel + registered + " (a registered region may be offline).</p>\n";
        }

        /// <summary>The online count, as the page prints it.</summary>
        public static string AgentsLine(long online)
        {
            return "<p>" + AgentsLabel + online + " (approximate).</p>\n";
        }

        /// <summary>The status page: the word, the operator's message, one row for each service, and the two counts (labelled registered and approximate) when there are any.</summary>
        public static string StatusPage(StatusReply status)
        {
            StringBuilder page = new StringBuilder("<h1>Grid status</h1>\n");
            page.Append(StatusLine(status.Status));
            if (!String.IsNullOrWhiteSpace(status.Message))
                page.Append(MessageLine(status.Message));

            if (status.Services.Count > 0)
            {
                page.Append("<table>\n<tr><th>Service</th><th>Status</th></tr>\n");
                foreach (ServiceStatus service in status.Services)
                    page.Append(ServiceRow(service));

                page.Append("</table>\n");
            }

            if (status.Regions != null)
                page.Append(RegionsLine(status.Regions.Registered));
            if (status.Agents != null)
                page.Append(AgentsLine(status.Agents.Online));

            page.Append("<p class=\"note\">Checked at ").Append(PageLayout.Encode(status.CheckedAt)).Append(".</p>");
            return page.ToString();
        }
    }
}
