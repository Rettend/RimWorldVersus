using System;
using System.Xml;
using System.Collections.Generic;

namespace Multiplayer.Client
{
    public class CustomXmlWriter : XmlWriter
    {
        public XmlDocument doc;
        public XmlNode current;
        public XmlAttribute attr;

        readonly HashSet<string> thingIds = new();
        readonly List<XmlNode> pawnRelations = new();

        internal void FinishPawnRelations()
        {
            // Records precede world pawns and maps. Only the complete snapshot proves a target is missing.
            foreach (var node in pawnRelations)
            {
                string id = node.InnerText;
                if (thingIds.Contains(id.Substring("Thing_".Length))) continue;
                var entry = node.Name == "otherPawn" ? node.ParentNode : node;
                entry.ParentNode.RemoveChild(entry);
                // The checker groups references by ID and tag, so retain any unrelated diagnostic.
                var checks = Verse.Scribe.saver.loadIDsErrorsChecker.referenced;
                var key = new Verse.DebugLoadIDsSavingErrorsChecker.ReferencedObject(id, node.Name);
                if (checks.Contains(key) && !StillReferenced(node.Name, id))
                    checks.Remove(key);
            }
        }

        bool StillReferenced(string tag, string id)
        {
            foreach (XmlNode node in doc.GetElementsByTagName(tag))
                if (node.FirstChild is XmlText text && text.Value == id)
                    return true;
            return false;
        }

        public override WriteState WriteState => throw new NotImplementedException();

        public CustomXmlWriter()
        {
            doc = new XmlDocument();
            current = doc;
        }

        public override void Flush()
        {
        }

        public override void WriteStartDocument()
        {
        }

        public override void WriteEndDocument()
        {
        }

        public override void WriteStartElement(string prefix, string localName, string ns)
        {
            CustomXmlElement newChild = new CustomXmlElement(prefix, localName, ns, doc);
            current.AppendChild(newChild);
            current = newChild;
        }

        public override void WriteEndElement()
        {
            if (current.ParentNode is CustomXmlElement parent) {
                current = parent;
            } else {
                doc.AppendChild(current);
            }
        }

        public override void WriteString(string str)
        {
            XmlText newChild = doc.CreateTextNode(str);
            if (attr != null) {
                attr.AppendChild(newChild);
            } else {
                current.AppendChild(newChild);
                if (current.Name == "id" && current.ParentNode?["def"] != null)
                    thingIds.Add(str);
                else if ((current.Name == "otherPawn" && current.ParentNode?.ParentNode?.Name == "directRelations" ||
                          current.Name == "li" && current.ParentNode?.Name == "references" &&
                          current.ParentNode.ParentNode?.ParentNode?.ParentNode?.ParentNode?.Name == "relationshipRecords") &&
                         str.StartsWith("Thing_", StringComparison.Ordinal))
                    pawnRelations.Add(current);
            }
        }

        public override void WriteStartAttribute(string prefix, string localName, string ns)
        {
            attr = doc.CreateAttribute(prefix, localName, ns);
            ((XmlElement)current).SetAttributeNode(attr);
        }

        public override void WriteEndAttribute()
        {
            attr = null;
        }

        public override string LookupPrefix(string ns)
        {
            throw new NotImplementedException();
        }

        public override void WriteBase64(byte[] buffer, int index, int count)
        {
            throw new NotImplementedException();
        }

        public override void WriteCData(string text)
        {
            throw new NotImplementedException();
        }

        public override void WriteCharEntity(char ch)
        {
            throw new NotImplementedException();
        }

        public override void WriteChars(char[] buffer, int index, int count)
        {
            throw new NotImplementedException();
        }

        public override void WriteComment(string text)
        {
            throw new NotImplementedException();
        }

        public override void WriteDocType(string name, string pubid, string sysid, string subset)
        {
            throw new NotImplementedException();
        }

        public override void WriteEntityRef(string name)
        {
            throw new NotImplementedException();
        }

        public override void WriteFullEndElement()
        {
            throw new NotImplementedException();
        }

        public override void WriteProcessingInstruction(string name, string text)
        {
            throw new NotImplementedException();
        }

        public override void WriteRaw(char[] buffer, int index, int count)
        {
            throw new NotImplementedException();
        }

        public override void WriteRaw(string data)
        {
            throw new NotImplementedException();
        }

        public override void WriteStartDocument(bool standalone)
        {
            throw new NotImplementedException();
        }

        public override void WriteSurrogateCharEntity(char lowChar, char highChar)
        {
            throw new NotImplementedException();
        }

        public override void WriteWhitespace(string ws)
        {
            throw new NotImplementedException();
        }
    }
}
