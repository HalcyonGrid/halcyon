using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using OpenSim.Data.MySQL;

namespace Halcyon.AdminApi.Regions
{
    /// <summary>
    /// The region XML the website toolkit serves (<c>RegXML.aspx</c>, ADR 0017 point 2: a protocol, and permanent), written from definitions:
    /// <c>&lt;Regions&gt;&lt;Root&gt;&lt;Config sim_UUID="..." .../&gt;&lt;/Root&gt;&lt;/Regions&gt;</c>, one <c>Root</c> for each definition, the attributes in the toolkit's order with its
    /// formats (booleans in lower case, UUIDs in lower-case hyphenated form). A region that keeps using the web loader (<c>regionload_webserver_url</c>) can point it at
    /// <c>GET /v1/regions/by-port/{port}?format=regionxml</c>. <c>lastmap_uuid</c> and <c>lastmap_refresh</c> are written as the toolkit writes a new region's (the simulator
    /// does not read them); an attribute the simulator does not know is ignored by its loader, so a later one can be added without breaking it. <b>A definition with no owner</b>
    /// (the nil UUID, which is what one made with no <c>ownerId</c> has) also gets <c>master_avatar_first</c>, <c>_last</c> and <c>_pass</c>: the simulator asks for them when the owner is
    /// missing, and a process with no terminal stops. The toolkit's own documents always have an owner, so they never carry these, and the fixture is matched for a definition that has one.
    /// </summary>
    public static class RegionXml
    {
        public const string ContentType = "text/xml";

        /// <summary>The document for these definitions (the caller chooses which: the API gives only the enabled ones). No XML declaration, as the toolkit writes none.</summary>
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
                    if (region.OwnerId == Guid.Empty)
                    {
                        // A region with no owner makes RegionInfo ask for the master avatar's names, and a process with no terminal stops ("master_avatar_first is missing").
                        // The toolkit always has an owner, so its document never has these; the sample region files of this repository give them the same way.
                        xml.WriteAttributeString("master_avatar_first", "Test");
                        xml.WriteAttributeString("master_avatar_last", "User");
                        xml.WriteAttributeString("master_avatar_pass", "test");
                    }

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
