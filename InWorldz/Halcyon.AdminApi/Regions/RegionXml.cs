using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using OpenSim.Data.MySQL;
using OpenSim.Framework.Communications;

namespace Halcyon.AdminApi.Regions
{
    /// <summary>
    /// The region XML the website toolkit serves (<c>RegXML.aspx</c>, ADR 0017 point 2: a protocol, and permanent), written from definitions:
    /// <c>&lt;Regions&gt;&lt;Root&gt;&lt;Config sim_UUID="..." .../&gt;&lt;/Root&gt;&lt;/Regions&gt;</c>, one <c>Root</c> for each definition, the attributes in the toolkit's order with its
    /// formats (booleans in lower case, UUIDs in lower-case hyphenated form). A region that keeps using the web loader (<c>regionload_webserver_url</c>) can point it at
    /// <c>GET /v1/regions/by-port/{port}?format=regionxml</c>. <c>lastmap_uuid</c> and <c>lastmap_refresh</c> are written as the toolkit writes a new region's (the simulator
    /// does not read them); an attribute the simulator does not know is ignored by its loader, so a later one can be added without breaking it.
    ///
    /// <para><b>A definition needs an owner</b> (the API refuses to make one without), and the document never carries a master avatar's names or a password: with an owner the simulator
    /// asks for neither. A definition that is stored without one (written by SQL) or with a name the XML cannot hold is <b>not served</b>: <see cref="Problem"/> says so, and the route
    /// answers for that port with a handled error. The simulator would otherwise ask a terminal for a master avatar, or make an account called Test User, and a name with a
    /// non-character makes the writer throw.</para>
    /// </summary>
    public static class RegionXml
    {
        public const string ContentType = "text/xml";

        /// <summary>
        /// Why a stored definition cannot be written as region XML, or null when it can: a name the rules refuse (a non-character stops the XML writer; a leading <c>$</c> is replaced by
        /// an environment variable by the simulator's configuration reader), or no owner. Never the name or any value, so the sentence can be answered and logged.
        /// </summary>
        public static string Problem(RegionDefinition region)
        {
            if (!RegionDefinitionRules.IsValidName(region.Name))
                return "its name is not one the API accepts (a control, format or non-character, a leading $ or space)";
            if (region.OwnerId == Guid.Empty)
                return "it has no owner (ownerId is the nil UUID)";
            return null;
        }

        /// <summary>The document for these definitions (the caller chooses which: the API gives only the enabled ones, and has checked <see cref="Problem"/>). No XML declaration, as the toolkit writes none.</summary>
        /// <exception cref="ArgumentException">A definition has a character the XML cannot hold.</exception>
        public static string Build(IEnumerable<RegionDefinition> regions)
        {
            StringWriter text = new StringWriter(CultureInfo.InvariantCulture);
            XmlWriterSettings settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false, ConformanceLevel = ConformanceLevel.Document };
            using (XmlWriter xml = XmlWriter.Create(text, settings))
            {
                xml.WriteStartElement("Regions");
                foreach (RegionDefinition region in regions)
                {
                    xml.WriteStartElement("Root");
                    xml.WriteStartElement("Config");
                    xml.WriteAttributeString("sim_UUID", region.Id.ToString("D"));
                    xml.WriteAttributeString("sim_name", region.Name);
                    xml.WriteAttributeString("sim_location_x", region.LocationX.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("sim_location_y", region.LocationY.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("internal_ip_address", region.InternalAddress);
                    xml.WriteAttributeString("internal_ip_port", region.InternalPort.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("allow_alternate_ports", Flag(region.AllowAlternatePorts));
                    xml.WriteAttributeString("external_host_name", region.ExternalHost);
                    xml.WriteAttributeString("master_avatar_uuid", region.OwnerId.ToString("D"));
                    xml.WriteAttributeString("lastmap_uuid", Guid.Empty.ToString("D"));
                    xml.WriteAttributeString("lastmap_refresh", "0");
                    xml.WriteAttributeString("nonphysical_prim_max", region.NonphysicalPrimMax.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("physical_prim_max", region.PhysicalPrimMax.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("clamp_prim_size", Flag(region.ClampPrimSize));
                    xml.WriteAttributeString("object_capacity", region.ObjectCapacity.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("region_product", region.Product.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("region_access", region.Access.ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("outside_ip", region.OutsideIp ?? String.Empty);
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }

                xml.WriteEndElement();
            }

            return text.ToString();
        }

        private static string Flag(bool value)
        {
            return value ? "true" : "false";
        }
    }
}
