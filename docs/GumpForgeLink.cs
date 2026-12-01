using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Server;
using Server.Gumps;
using Server.Mobiles;
using Server.Items;
using Server.Network;
using Server.Commands;
using Server.Targeting;
using Server.Accounting;

namespace Server.GumpForge
{
    public class GumpForgeLink
    {
        private static TcpListener m_Listener;
        private static List<LinkConnection> m_Connections = new List<LinkConnection>();

        private static readonly string[] m_MagerySpellNames = new string[]
        {
            "Clumsy", "Create Food", "Feeblemind", "Heal", "Magic Arrow", "Night Sight", "Reactive Armor", "Weaken",
            "Agility", "Cunning", "Cure", "Harm", "Magic Trap", "Magic Untrap", "Protection", "Strength",
            "Bless", "Fireball", "Magic Lock", "Poison", "Telekinesis", "Teleport", "Unlock", "Wall of Stone",
            "Arch Cure", "Arch Protection", "Curse", "Fire Field", "Greater Heal", "Lightning", "Mana Drain", "Recall",
            "Blade Spirits", "Dispel Field", "Incognito", "Magic Reflection", "Mind Blast", "Paralyze", "Poison Field", "Summ. Creature",
            "Dispel", "Energy Bolt", "Explosion", "Invisibility", "Mark", "Mass Curse", "Paralyze Field", "Reveal",
            "Chain Lightning", "Energy Field", "Flamestrike", "Gate Travel", "Mana Vampire", "Mass Dispel", "Meteor Swarm", "Polymorph",
            "Earthquake", "Energy Vortex", "Resurrection", "Summon Air Elem.", "Summon Daemon", "Summon Earth Elem.", "Summon Fire Elem.", "Summon Water Elem."
        };

        public static void Initialize()
        {
            CommandSystem.Register("GumpForge", AccessLevel.Counselor, new CommandEventHandler(GumpForge_OnCommand));
            CommandSystem.Register("gf", AccessLevel.Counselor, new CommandEventHandler(GumpForge_OnCommand));
            CommandSystem.Register("gflink", AccessLevel.Counselor, new CommandEventHandler(GumpForge_OnCommand));

            try
            {
                m_Listener = new TcpListener(IPAddress.Any, 2595);
                m_Listener.Start();
                m_Listener.BeginAcceptTcpClient(new AsyncCallback(OnAccept), null);
                Console.WriteLine("--------------------------------------------------");
                Console.WriteLine("[GumpForgeLink] Listening on port 2595 for client links");
                Console.WriteLine("[GumpForgeLink] Authenticate using staff Account credentials.");
                Console.WriteLine("--------------------------------------------------");
            }
            catch (Exception e)
            {
                Console.WriteLine(string.Format("[GumpForgeLink] Error starting server: {0}", e.Message));
            }
        }

        [Usage("GumpForge")]
        [Aliases("gf", "gflink")]
        [Description("Binds target cursor to serialize a gump, item, or player context to GumpForge editor.")]
        private static void GumpForge_OnCommand(CommandEventArgs e)
        {
            Mobile from = e.Mobile;
            Account acct = from.Account as Account;
            if (acct == null) return;

            LinkConnection activeConn = FindActiveConnection(acct);

            if (activeConn == null)
            {
                from.SendMessage(0x22, "You must connect GumpForge client and log in with this staff account first!");
                return;
            }

            from.Target = new GumpForgeTarget(activeConn);
            from.SendMessage(0x5a, "Target a player to load their context (and any open gump), or target an item/NPC to capture its gump.");
        }

        private static LinkConnection FindActiveConnection(Account acct)
        {
            lock (m_Connections)
            {
                for (int i = 0; i < m_Connections.Count; i++)
                {
                    LinkConnection conn = m_Connections[i];
                    if (conn.IsConnected && conn.IsAuthenticated && conn.Account == acct)
                    {
                        return conn;
                    }
                }
                // Fallback: if only one authenticated connection exists on localhost/dev server, return it
                for (int i = 0; i < m_Connections.Count; i++)
                {
                    LinkConnection conn = m_Connections[i];
                    if (conn.IsConnected && conn.IsAuthenticated)
                    {
                        return conn;
                    }
                }
            }
            return null;
        }

        private static void OnAccept(IAsyncResult ar)
        {
            try
            {
                TcpClient client = m_Listener.EndAcceptTcpClient(ar);
                lock (m_Connections)
                {
                    m_Connections.Add(new LinkConnection(client));
                }
            }
            catch { }

            try
            {
                m_Listener.BeginAcceptTcpClient(new AsyncCallback(OnAccept), null);
            }
            catch { }
        }

        private class GumpForgeTarget : Target
        {
            private LinkConnection m_Connection;

            public GumpForgeTarget(LinkConnection conn) : base(18, false, TargetFlags.None)
            {
                m_Connection = conn;
            }

            protected override void OnTarget(Mobile from, object targeted)
            {
                if (m_Connection == null || !m_Connection.IsConnected)
                {
                    from.SendMessage(0x22, "The GumpForge link connection was lost.");
                    return;
                }

                Mobile targetedMobile = targeted as Mobile;
                if (targetedMobile != null)
                {
                    m_Connection.SubjectPlayer = targetedMobile;
                    from.SendMessage(0x5a, string.Format("[GumpForge] Targeted mobile '{0}'. Context & properties sent.", targetedMobile.Name));

                    string playerJson = BuildTargetAcquiredJson(targetedMobile.Name, targetedMobile.Serial.Value, "Player", GetReflectedProperties(targetedMobile));
                    m_Connection.SendPacket(0x82, playerJson);

                    // Enumerate all open server Gumps on the targeted mobile and send the list (0x85)
                    List<Gump> openGumps = GetOpenGumps(targetedMobile);
                    string openListJson = BuildOpenGumpsListJson(targetedMobile, openGumps);
                    m_Connection.SendPacket(0x85, openListJson);

                    if (openGumps.Count > 0)
                    {
                        Gump latestGump = openGumps[openGumps.Count - 1];
                        string gumpJson = GumpSerializer.Serialize(latestGump);
                        m_Connection.SendPacket(0x83, gumpJson);
                        from.SendMessage(0x5a, string.Format("[GumpForge] Captured open gump '{0}' ({1} open gump(s) listed in GumpForge).", latestGump.GetType().Name, openGumps.Count));
                    }
                    return;
                }

                Item targetedItem = targeted as Item;
                if (targetedItem != null)
                {
                    string itemName = targetedItem.Name;
                    if (string.IsNullOrEmpty(itemName))
                        itemName = targetedItem.GetType().Name;

                    from.SendMessage(0x5a, string.Format("[GumpForge] Targeted item '{0}' (0x{1:X}). Capturing properties and gump...", itemName, targetedItem.Serial.Value));

                    string itemJson = BuildTargetAcquiredJson(itemName, targetedItem.Serial.Value, "Item", GetReflectedProperties(targetedItem));
                    m_Connection.SendPacket(0x82, itemJson);

                    CaptureAndSendItemGump(m_Connection, from, targetedItem);
                }
            }
        }

        private static void CaptureAndSendItemGump(LinkConnection conn, Mobile gm, Item targetedItem)
        {
            Mobile subject = conn.SubjectPlayer;
            if (subject == null || subject.Deleted)
            {
                subject = gm;
            }

            List<Gump> oldSubjectGumps = GetOpenGumps(subject);
            List<Gump> oldGmGumps = GetOpenGumps(gm);

            try
            {
                targetedItem.OnDoubleClick(subject);
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[GumpForgeLink] OnDoubleClick(subject) exception: {0}", ex.Message));
            }

            Gump newGump = FindNewGump(oldSubjectGumps, GetOpenGumps(subject));
            if (newGump == null && subject != gm)
            {
                newGump = FindNewGump(oldGmGumps, GetOpenGumps(gm));
                if (newGump == null)
                {
                    try
                    {
                        targetedItem.OnDoubleClick(gm);
                    }
                    catch { }
                    newGump = FindNewGump(oldGmGumps, GetOpenGumps(gm));
                }
            }

            if (newGump != null)
            {
                string gumpJson = GumpSerializer.Serialize(newGump);
                conn.SendPacket(0x83, gumpJson);
                if (gm != null)
                {
                    gm.SendMessage(0x5a, string.Format("[GumpForge] Captured server gump '{0}' ({1} entries).", newGump.GetType().Name, newGump.Entries.Count));
                }
                return;
            }

            // No server-side Gump was added to NetState. Check for client-rendered item gumps (Spellbook, Container, BaseBook).
            Spellbook spellbook = targetedItem as Spellbook;
            if (spellbook != null)
            {
                string sbJson = SynthesizeSpellbookGump(spellbook);
                conn.SendPacket(0x83, sbJson);
                if (gm != null)
                {
                    gm.SendMessage(0x5a, string.Format("[GumpForge] Synthesized client Spellbook gump ({0} spells).", spellbook.SpellCount));
                }
                return;
            }

            BaseBook book = targetedItem as BaseBook;
            if (book != null)
            {
                string bookJson = SynthesizeBookGump(book);
                conn.SendPacket(0x83, bookJson);
                if (gm != null)
                {
                    gm.SendMessage(0x5a, string.Format("[GumpForge] Synthesized client Book gump '{0}'.", book.Title));
                }
                return;
            }

            Container container = targetedItem as Container;
            if (container != null)
            {
                string contJson = SynthesizeContainerGump(container);
                conn.SendPacket(0x83, contJson);
                if (gm != null)
                {
                    gm.SendMessage(0x5a, string.Format("[GumpForge] Synthesized client Container gump (GumpID 0x{0:X}, {1} items).", container.GumpID, container.Items.Count));
                }
                return;
            }

            conn.SendPacket(0x84, "{\"message\":\"No gump was spawned by this item.\"}");
        }

        private static List<Gump> GetOpenGumps(Mobile m)
        {
            List<Gump> list = new List<Gump>();
            if (m == null) return list;

            try
            {
                if (m.NetState != null && m.NetState.Gumps != null)
                {
                    foreach (Gump g in m.NetState.Gumps)
                    {
                        if (g != null)
                            list.Add(g);
                    }
                    return list;
                }
            }
            catch { }

            // Fallback reflection if server fork stores Gumps on Mobile
            try
            {
                PropertyInfo prop = m.GetType().GetProperty("Gumps", BindingFlags.Instance | BindingFlags.Public);
                if (prop != null)
                {
                    IEnumerable enumerable = prop.GetValue(m, null) as IEnumerable;
                    if (enumerable != null)
                    {
                        foreach (object obj in enumerable)
                        {
                            Gump g = obj as Gump;
                            if (g != null)
                                list.Add(g);
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        private static Gump FindNewGump(List<Gump> before, List<Gump> after)
        {
            for (int i = after.Count - 1; i >= 0; i--)
            {
                Gump g = after[i];
                if (!before.Contains(g))
                {
                    return g;
                }
            }
            return null;
        }

        private static List<KeyValuePair<string, string>> GetReflectedProperties(object obj)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            if (obj == null) return list;

            HashSet<string> addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Mobile mob = obj as Mobile;
            if (mob != null)
            {
                AddKeyVal(list, addedKeys, "Name", mob.Name != null ? mob.Name : "");
                AddKeyVal(list, addedKeys, "Serial", mob.Serial.Value.ToString());
                AddKeyVal(list, addedKeys, "AccessLevel", mob.AccessLevel.ToString());
                AddKeyVal(list, addedKeys, "Str", mob.Str.ToString());
                AddKeyVal(list, addedKeys, "Dex", mob.Dex.ToString());
                AddKeyVal(list, addedKeys, "Int", mob.Int.ToString());
                AddKeyVal(list, addedKeys, "Hits", mob.Hits.ToString());
                AddKeyVal(list, addedKeys, "HitsMax", mob.HitsMax.ToString());
                AddKeyVal(list, addedKeys, "Stam", mob.Stam.ToString());
                AddKeyVal(list, addedKeys, "StamMax", mob.StamMax.ToString());
                AddKeyVal(list, addedKeys, "Mana", mob.Mana.ToString());
                AddKeyVal(list, addedKeys, "ManaMax", mob.ManaMax.ToString());
                AddKeyVal(list, addedKeys, "Karma", mob.Karma.ToString());
                AddKeyVal(list, addedKeys, "Fame", mob.Fame.ToString());
                AddKeyVal(list, addedKeys, "Gold", mob.TotalGold.ToString());
            }

            Item item = obj as Item;
            if (item != null)
            {
                AddKeyVal(list, addedKeys, "ItemName", item.Name != null ? item.Name : item.GetType().Name);
                AddKeyVal(list, addedKeys, "ItemID", item.ItemID.ToString());
                AddKeyVal(list, addedKeys, "Hue", item.Hue.ToString());
                AddKeyVal(list, addedKeys, "Amount", item.Amount.ToString());
                AddKeyVal(list, addedKeys, "Serial", item.Serial.Value.ToString());
            }

            Type type = obj.GetType();
            PropertyInfo[] props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < props.Length; i++)
            {
                PropertyInfo prop = props[i];
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
                if (IsSensitiveKey(prop.Name)) continue;

                Type pType = prop.PropertyType;
                if (pType.IsPrimitive || pType == typeof(string) || pType == typeof(decimal) || pType.IsEnum || pType.Name == "Serial" || pType.Name == "AccessLevel" || pType.Name == "Map" || pType.Name == "Point3D")
                {
                    try
                    {
                        object val = prop.GetValue(obj, null);
                        if (val != null)
                        {
                            AddKeyVal(list, addedKeys, prop.Name, val.ToString());
                        }
                    }
                    catch { }
                }
            }

            FieldInfo[] fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (IsSensitiveKey(field.Name)) continue;

                Type fType = field.FieldType;
                if (fType.IsPrimitive || fType == typeof(string) || fType == typeof(decimal) || fType.IsEnum)
                {
                    try
                    {
                        object val = field.GetValue(obj);
                        if (val != null)
                        {
                            AddKeyVal(list, addedKeys, field.Name, val.ToString());
                        }
                    }
                    catch { }
                }
            }

            // Deep-reflect Mobile Skills and Ultima-Adventures CharacterDatabase (Player Stone in BankBox)
            if (mob != null)
            {
                try
                {
                    if (mob.Skills != null)
                    {
                        for (int i = 0; i < mob.Skills.Length; i++)
                        {
                            Skill sk = mob.Skills[i];
                            if (sk != null)
                            {
                                string sName = sk.SkillName.ToString();
                                AddKeyVal(list, addedKeys, "Skills." + sName + ".Value", sk.Value.ToString("F1"));
                                AddKeyVal(list, addedKeys, "Skills." + sName + ".Base", sk.Base.ToString("F1"));
                                AddKeyVal(list, addedKeys, "Skills." + sName + ".Cap", sk.Cap.ToString("F1"));
                                AddKeyVal(list, addedKeys, sName, sk.Value.ToString("F1"));
                            }
                        }
                    }
                }
                catch { }

                try
                {
                    BankBox bank = mob.FindBankNoCreate();
                    if (bank != null && bank.Items != null)
                    {
                        for (int i = 0; i < bank.Items.Count; i++)
                        {
                            Item bankItem = bank.Items[i];
                            if (bankItem != null && bankItem.GetType().Name.IndexOf("CharacterDatabase", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                Type dbType = bankItem.GetType();
                                PropertyInfo[] dbProps = dbType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                                for (int p = 0; p < dbProps.Length; p++)
                                {
                                    PropertyInfo dbProp = dbProps[p];
                                    if (!dbProp.CanRead || dbProp.GetIndexParameters().Length > 0) continue;
                                    if (dbProp.DeclaringType == typeof(Item) || dbProp.DeclaringType == typeof(object)) continue;
                                    if (IsSensitiveKey(dbProp.Name)) continue;

                                    Type pt = dbProp.PropertyType;
                                    if (pt.IsPrimitive || pt == typeof(string) || pt.IsEnum)
                                    {
                                        try
                                        {
                                            object val = dbProp.GetValue(bankItem, null);
                                            if (val != null)
                                            {
                                                AddKeyVal(list, addedKeys, "CharacterDatabase." + dbProp.Name, val.ToString());
                                                AddKeyVal(list, addedKeys, dbProp.Name, val.ToString());
                                            }
                                        }
                                        catch { }
                                    }
                                }

                                FieldInfo[] dbFields = dbType.GetFields(BindingFlags.Public | BindingFlags.Instance);
                                for (int f = 0; f < dbFields.Length; f++)
                                {
                                    FieldInfo dbField = dbFields[f];
                                    if (dbField.DeclaringType == typeof(Item) || dbField.DeclaringType == typeof(object)) continue;
                                    if (IsSensitiveKey(dbField.Name)) continue;

                                    Type ft = dbField.FieldType;
                                    if (ft.IsPrimitive || ft == typeof(string) || ft.IsEnum)
                                    {
                                        try
                                        {
                                            object val = dbField.GetValue(bankItem);
                                            if (val != null)
                                            {
                                                AddKeyVal(list, addedKeys, "CharacterDatabase." + dbField.Name, val.ToString());
                                                AddKeyVal(list, addedKeys, dbField.Name, val.ToString());
                                            }
                                        }
                                        catch { }
                                    }
                                }
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            return list;
        }

        private static void AddKeyVal(List<KeyValuePair<string, string>> list, HashSet<string> addedKeys, string key, string val)
        {
            if (string.IsNullOrEmpty(key) || addedKeys.Contains(key)) return;
            addedKeys.Add(key);
            list.Add(new KeyValuePair<string, string>(key, val != null ? val : ""));
        }

        private static bool IsSensitiveKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return true;
            string lower = key.ToLowerInvariant();
            return lower.Contains("pass") ||
                   lower.Contains("hash") ||
                   lower.Contains("salt") ||
                   lower.Contains("account") ||
                   lower.Contains("acct") ||
                   lower.Contains("socket") ||
                   lower.Contains("netstate") ||
                   lower.Contains("address") ||
                   lower.Contains("token") ||
                   lower.Contains("secret");
        }

        private static string BuildTargetAcquiredJson(string name, int serial, string targetType, List<KeyValuePair<string, string>> props)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"success\":true,");
            sb.AppendFormat("\"name\":\"{0}\",", EscapeJson(name));
            sb.AppendFormat("\"serial\":{0},", serial);
            sb.Append("\"properties\":[");

            for (int i = 0; i < props.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.AppendFormat("{{\"name\":\"{0}\",\"value\":\"{1}\"}}", EscapeJson(props[i].Key), EscapeJson(props[i].Value));
            }

            if (props.Count > 0) sb.Append(",");
            sb.AppendFormat("{{\"name\":\"TargetType\",\"value\":\"{0}\"}}", EscapeJson(targetType));

            sb.Append("]}");
            return sb.ToString();
        }

        private static string BuildOpenGumpsListJson(Mobile m, List<Gump> gumps)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"playerName\":\"{0}\",", EscapeJson(m != null && m.Name != null ? m.Name : ""));
            sb.AppendFormat("\"playerSerial\":{0},", m != null ? m.Serial.Value : 0);
            sb.Append("\"gumps\":[");

            for (int i = 0; i < gumps.Count; i++)
            {
                Gump g = gumps[i];
                if (g == null) continue;
                if (i > 0) sb.Append(",");
                Type gType = g.GetType();
                int entryCount = g.Entries != null ? g.Entries.Count : 0;
                sb.Append("{");
                sb.AppendFormat("\"index\":{0},", i);
                sb.AppendFormat("\"typeId\":{0},", g.TypeID);
                sb.AppendFormat("\"className\":\"{0}\",", EscapeJson(gType.Name));
                sb.AppendFormat("\"fullName\":\"{0}\",", EscapeJson(gType.FullName != null ? gType.FullName : gType.Name));
                sb.AppendFormat("\"entryCount\":{0}", entryCount);
                sb.Append("}");
            }

            sb.Append("]}");
            return sb.ToString();
        }

        private static string SynthesizeSpellbookGump(Spellbook book)
        {
            int bookGumpId = 2220; // 0x8AC Magery Spellbook
            string typeName = book.GetType().Name;
            if (typeName.IndexOf("Necro", StringComparison.OrdinalIgnoreCase) >= 0) bookGumpId = 0x2B00;
            else if (typeName.IndexOf("Chival", StringComparison.OrdinalIgnoreCase) >= 0 || typeName.IndexOf("Paladin", StringComparison.OrdinalIgnoreCase) >= 0) bookGumpId = 0x2B01;
            else if (typeName.IndexOf("Bushido", StringComparison.OrdinalIgnoreCase) >= 0) bookGumpId = 0x2B02;
            else if (typeName.IndexOf("Ninjitsu", StringComparison.OrdinalIgnoreCase) >= 0) bookGumpId = 0x2B03;
            else if (typeName.IndexOf("Arcan", StringComparison.OrdinalIgnoreCase) >= 0 || typeName.IndexOf("Weav", StringComparison.OrdinalIgnoreCase) >= 0) bookGumpId = 0x2B04;
            else if (typeName.IndexOf("Mystic", StringComparison.OrdinalIgnoreCase) >= 0 || typeName.IndexOf("Element", StringComparison.OrdinalIgnoreCase) >= 0) bookGumpId = 0x2B2F;

            ulong content = book.Content;

            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"gumpClassName\":\"{0}\",", EscapeJson(typeName));
            sb.Append("\"isClientSynthesized\":true,");
            sb.Append("\"gumpX\":100,\"gumpY\":100,\"isDraggable\":true,\"isClosable\":true,\"isResizable\":false,\"canvasWidth\":400,\"canvasHeight\":250,");
            sb.Append("\"pages\":[");

            // Page 0: Cover & Circle Tabs
            sb.Append("{\"pageNumber\":0,\"name\":\"Page 0\",\"elements\":[");
            sb.AppendFormat("{{\"type\":\"Image\",\"name\":\"Spellbook_Cover\",\"x\":0,\"y\":0,\"width\":400,\"height\":250,\"properties\":{{\"gumpId\":{0},\"hue\":{1}}}}}", bookGumpId, book.Hue);
            if (bookGumpId == 2220)
            {
                sb.Append(",{\"type\":\"Button\",\"name\":\"Tab_1_2\",\"x\":58,\"y\":196,\"width\":32,\"height\":20,\"properties\":{\"normalId\":2225,\"pressedId\":2225,\"buttonId\":0,\"buttonType\":\"Page\",\"param\":1}}");
                sb.Append(",{\"type\":\"Button\",\"name\":\"Tab_3_4\",\"x\":93,\"y\":196,\"width\":32,\"height\":20,\"properties\":{\"normalId\":2226,\"pressedId\":2226,\"buttonId\":0,\"buttonType\":\"Page\",\"param\":2}}");
                sb.Append(",{\"type\":\"Button\",\"name\":\"Tab_5_6\",\"x\":130,\"y\":196,\"width\":32,\"height\":20,\"properties\":{\"normalId\":2227,\"pressedId\":2227,\"buttonId\":0,\"buttonType\":\"Page\",\"param\":3}}");
                sb.Append(",{\"type\":\"Button\",\"name\":\"Tab_7_8\",\"x\":164,\"y\":196,\"width\":32,\"height\":20,\"properties\":{\"normalId\":2228,\"pressedId\":2228,\"buttonId\":0,\"buttonType\":\"Page\",\"param\":4}}");
            }
            sb.Append("]}");

            // Pages 1..4: Circles
            for (int spread = 1; spread <= 4; spread++)
            {
                sb.AppendFormat(",{{\"pageNumber\":{0},\"name\":\"Page {0}\",\"elements\":[", spread);
                List<string> els = new List<string>();

                if (spread > 1)
                {
                    els.Add(string.Format("{{\"type\":\"Button\",\"name\":\"Prev_{0}\",\"x\":50,\"y\":8,\"width\":20,\"height\":20,\"properties\":{{\"normalId\":2235,\"pressedId\":2235,\"buttonId\":0,\"buttonType\":\"Page\",\"param\":{0}}}}}", spread - 1));
                }
                if (spread < 4)
                {
                    els.Add(string.Format("{{\"type\":\"Button\",\"name\":\"Next_{0}\",\"x\":321,\"y\":8,\"width\":20,\"height\":20,\"properties\":{{\"normalId\":2236,\"pressedId\":2236,\"buttonId\":0,\"buttonType\":\"Page\",\"param\":{0}}}}}", spread + 1));
                }

                int leftCircle = (spread - 1) * 2 + 1;
                int rightCircle = leftCircle + 1;

                els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Circle_{0}\",\"x\":85,\"y\":10,\"width\":80,\"height\":20,\"properties\":{{\"text\":\"Circle {0}\",\"hue\":904,\"font\":1}}}}", leftCircle));
                els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Circle_{0}\",\"x\":245,\"y\":10,\"width\":80,\"height\":20,\"properties\":{{\"text\":\"Circle {0}\",\"hue\":904,\"font\":1}}}}", rightCircle));

                int leftSlot = 0;
                for (int s = 0; s < 8; s++)
                {
                    int spellIdx = (leftCircle - 1) * 8 + s;
                    if (((content >> spellIdx) & 1UL) != 0 && spellIdx < m_MagerySpellNames.Length)
                    {
                        int y = 34 + leftSlot * 16;
                        string sName = m_MagerySpellNames[spellIdx];
                        els.Add(string.Format("{{\"type\":\"Button\",\"name\":\"Cast_{0}\",\"x\":62,\"y\":{1},\"width\":12,\"height\":12,\"properties\":{{\"normalId\":2103,\"pressedId\":2104,\"buttonId\":{2},\"buttonType\":\"Reply\",\"param\":0}}}}", EscapeJson(sName), y + 3, 100 + spellIdx));
                        els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Spell_{0}\",\"x\":78,\"y\":{1},\"width\":120,\"height\":18,\"properties\":{{\"text\":\"{0}\",\"hue\":0,\"font\":1}}}}", EscapeJson(sName), y));
                        leftSlot++;
                    }
                }

                int rightSlot = 0;
                for (int s = 0; s < 8; s++)
                {
                    int spellIdx = (rightCircle - 1) * 8 + s;
                    if (((content >> spellIdx) & 1UL) != 0 && spellIdx < m_MagerySpellNames.Length)
                    {
                        int y = 34 + rightSlot * 16;
                        string sName = m_MagerySpellNames[spellIdx];
                        els.Add(string.Format("{{\"type\":\"Button\",\"name\":\"Cast_{0}\",\"x\":225,\"y\":{1},\"width\":12,\"height\":12,\"properties\":{{\"normalId\":2103,\"pressedId\":2104,\"buttonId\":{2},\"buttonType\":\"Reply\",\"param\":0}}}}", EscapeJson(sName), y + 3, 100 + spellIdx));
                        els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Spell_{0}\",\"x\":241,\"y\":{1},\"width\":120,\"height\":18,\"properties\":{{\"text\":\"{0}\",\"hue\":0,\"font\":1}}}}", EscapeJson(sName), y));
                        rightSlot++;
                    }
                }

                sb.Append(string.Join(",", els.ToArray()));
                sb.Append("]}");
            }

            sb.Append("]}");
            return sb.ToString();
        }

        private static string SynthesizeContainerGump(Container container)
        {
            int gumpId = container.GumpID;
            if (gumpId <= 0) gumpId = 60; // Default backpack gump

            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"gumpClassName\":\"{0}\",", EscapeJson(container.GetType().Name));
            sb.Append("\"isClientSynthesized\":true,");
            sb.Append("\"gumpX\":100,\"gumpY\":100,\"isDraggable\":true,\"isClosable\":true,\"isResizable\":false,\"canvasWidth\":300,\"canvasHeight\":300,");
            sb.Append("\"pages\":[{\"pageNumber\":0,\"name\":\"Page 0\",\"elements\":[");

            List<string> els = new List<string>();
            els.Add(string.Format("{{\"type\":\"Image\",\"name\":\"ContainerBg_0x{0:X}\",\"x\":0,\"y\":0,\"width\":250,\"height\":220,\"properties\":{{\"gumpId\":{0},\"hue\":{1}}}}}", gumpId, container.Hue));

            if (container.Items != null)
            {
                for (int i = 0; i < container.Items.Count; i++)
                {
                    Item child = container.Items[i];
                    if (child == null || child.Deleted) continue;
                    string cName = child.Name;
                    if (string.IsNullOrEmpty(cName)) cName = child.GetType().Name;
                    els.Add(string.Format("{{\"type\":\"Item\",\"name\":\"{0}_{1}\",\"x\":{2},\"y\":{3},\"width\":44,\"height\":44,\"properties\":{{\"itemId\":{4},\"hue\":{5}}}}}",
                        EscapeJson(cName), i, child.X, child.Y, child.ItemID, child.Hue));
                }
            }

            sb.Append(string.Join(",", els.ToArray()));
            sb.Append("]}]}");
            return sb.ToString();
        }

        private static string SynthesizeBookGump(BaseBook book)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.AppendFormat("\"gumpClassName\":\"{0}\",", EscapeJson(book.GetType().Name));
            sb.Append("\"isClientSynthesized\":true,");
            sb.Append("\"gumpX\":100,\"gumpY\":100,\"isDraggable\":true,\"isClosable\":true,\"isResizable\":false,\"canvasWidth\":400,\"canvasHeight\":250,");
            sb.Append("\"pages\":[{\"pageNumber\":0,\"name\":\"Page 0\",\"elements\":[");

            List<string> els = new List<string>();
            els.Add("{\"type\":\"Image\",\"name\":\"Book_Cover\",\"x\":0,\"y\":0,\"width\":400,\"height\":250,\"properties\":{\"gumpId\":500,\"hue\":0}}");
            els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Book_Title\",\"x\":60,\"y\":35,\"width\":140,\"height\":20,\"properties\":{{\"text\":\"{0}\",\"hue\":0,\"font\":1}}}}", EscapeJson(book.Title != null ? book.Title : "")));
            els.Add("{\"type\":\"Label\",\"name\":\"Book_By\",\"x\":60,\"y\":110,\"width\":40,\"height\":20,\"properties\":{\"text\":\"by\",\"hue\":0,\"font\":1}}");
            els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Book_Author\",\"x\":60,\"y\":135,\"width\":140,\"height\":20,\"properties\":{{\"text\":\"{0}\",\"hue\":0,\"font\":1}}}}", EscapeJson(book.Author != null ? book.Author : "")));

            if (book.Pages != null && book.Pages.Length > 0 && book.Pages[0].Lines != null)
            {
                string[] lines = book.Pages[0].Lines;
                for (int i = 0; i < lines.Length && i < 8; i++)
                {
                    els.Add(string.Format("{{\"type\":\"Label\",\"name\":\"Line_{0}\",\"x\":225,\"y\":{1},\"width\":150,\"height\":18,\"properties\":{{\"text\":\"{2}\",\"hue\":0,\"font\":1}}}}",
                        i + 1, 34 + i * 18, EscapeJson(lines[i] != null ? lines[i] : "")));
                }
            }

            sb.Append(string.Join(",", els.ToArray()));
            sb.Append("]}]}");
            return sb.ToString();
        }

        private static class GumpSerializer
        {
            public static string Serialize(Gump g)
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("{");
                sb.AppendFormat("\"gumpClassName\":\"{0}\",", EscapeJson(g.GetType().Name));
                if (!string.IsNullOrEmpty(g.GetType().Namespace))
                {
                    sb.AppendFormat("\"namespace\":\"{0}\",", EscapeJson(g.GetType().Namespace));
                }
                sb.AppendFormat("\"gumpX\":{0},", g.X);
                sb.AppendFormat("\"gumpY\":{0},", g.Y);
                sb.AppendFormat("\"isDraggable\":{0},", g.Draggable ? "true" : "false");
                sb.AppendFormat("\"isClosable\":{0},", g.Closable ? "true" : "false");
                sb.AppendFormat("\"isResizable\":{0},", g.Resizable ? "true" : "false");
                sb.AppendFormat("\"isDisposable\":{0},", g.Disposable ? "true" : "false");
                sb.Append("\"pages\":[");

                Dictionary<int, List<string>> pageElements = new Dictionary<int, List<string>>();
                pageElements[0] = new List<string>();

                int currentPage = 0;
                int currentGroup = 0;

                for (int i = 0; i < g.Entries.Count; i++)
                {
                    GumpEntry entry = g.Entries[i];
                    if (entry == null) continue;

                    GumpPage gp = entry as GumpPage;
                    if (gp != null)
                    {
                        currentPage = gp.Page;
                        if (!pageElements.ContainsKey(currentPage))
                        {
                            pageElements[currentPage] = new List<string>();
                        }
                        continue;
                    }

                    GumpGroup gg = entry as GumpGroup;
                    if (gg != null)
                    {
                        currentGroup = gg.Group;
                        continue;
                    }

                    string elementJson = SerializeEntry(entry, g, i, currentGroup);
                    if (!string.IsNullOrEmpty(elementJson))
                    {
                        pageElements[currentPage].Add(elementJson);
                    }
                }

                List<string> pageList = new List<string>();
                foreach (KeyValuePair<int, List<string>> kvp in pageElements)
                {
                    if (kvp.Key == 0 || kvp.Value.Count > 0)
                    {
                        pageList.Add(string.Format("{{\"pageNumber\":{0},\"name\":\"Page {0}\",\"elements\":[{1}]}}",
                            kvp.Key, string.Join(",", kvp.Value.ToArray())));
                    }
                }

                sb.Append(string.Join(",", pageList.ToArray()));
                sb.Append("]}");
                return sb.ToString();
            }

            private static string SerializeEntry(GumpEntry entry, Gump gump, int index, int currentGroup)
            {
                string type = ResolveCanonicalType(entry);
                if (string.IsNullOrEmpty(type)) return null;

                int x = GetIntProp(entry, "X", 0);
                int y = GetIntProp(entry, "Y", 0);
                int width = GetIntProp(entry, "Width", 0);
                int height = GetIntProp(entry, "Height", 0);

                StringBuilder sb = new StringBuilder();
                sb.Append("{");
                sb.AppendFormat("\"type\":\"{0}\",", type);
                sb.AppendFormat("\"id\":\"{0}\",", Guid.NewGuid().ToString());
                sb.AppendFormat("\"name\":\"{0}_{1}\",", type, index + 1);
                sb.AppendFormat("\"x\":{0},", x);
                sb.AppendFormat("\"y\":{0},", y);
                sb.AppendFormat("\"width\":{0},", width);
                sb.AppendFormat("\"height\":{0},", height);
                sb.Append("\"properties\":{");

                List<string> props = new List<string>();

                if (type == "Background")
                {
                    props.Add(FormatInt("gumpId", GetProp(entry, "GumpID")));
                }
                else if (type == "Image")
                {
                    props.Add(FormatInt("gumpId", GetProp(entry, "GumpID")));
                    props.Add(FormatInt("hue", GetProp(entry, "Hue")));
                }
                else if (type == "ImageTiled")
                {
                    props.Add(FormatInt("gumpId", GetProp(entry, "GumpID") ?? GetProp(entry, "EntryID")));
                }
                else if (type == "AlphaRegion")
                {
                    // X, Y, Width, Height already written on element
                }
                else if (type == "Button")
                {
                    props.Add(FormatInt("normalId", GetProp(entry, "NormalID") ?? GetProp(entry, "EntryID1")));
                    props.Add(FormatInt("pressedId", GetProp(entry, "PressedID") ?? GetProp(entry, "EntryID2")));
                    props.Add(FormatInt("buttonId", GetProp(entry, "ButtonID")));
                    object bt = GetProp(entry, "Type");
                    props.Add(FormatString("buttonType", bt != null ? bt.ToString() : "Reply"));
                    props.Add(FormatInt("param", GetProp(entry, "Param")));
                }
                else if (type == "Check")
                {
                    props.Add(FormatInt("inactiveId", GetProp(entry, "InactiveID") ?? GetProp(entry, "EntryID1")));
                    props.Add(FormatInt("activeId", GetProp(entry, "ActiveID") ?? GetProp(entry, "EntryID2")));
                    props.Add(FormatInt("switchId", GetProp(entry, "SwitchID")));
                    props.Add(FormatBool("initialState", GetProp(entry, "InitialState")));
                }
                else if (type == "Radio")
                {
                    props.Add(FormatInt("inactiveId", GetProp(entry, "InactiveID") ?? GetProp(entry, "EntryID1")));
                    props.Add(FormatInt("activeId", GetProp(entry, "ActiveID") ?? GetProp(entry, "EntryID2")));
                    object grpObj = GetProp(entry, "GroupID");
                    props.Add(FormatInt("groupId", grpObj != null ? grpObj : currentGroup));
                    props.Add(FormatInt("switchId", GetProp(entry, "SwitchID")));
                    props.Add(FormatBool("initialState", GetProp(entry, "InitialState")));
                }
                else if (type == "Label")
                {
                    string labelText = ResolveGumpText(gump, GetProp(entry, "Text"));
                    props.Add(FormatString("text", labelText));
                    props.Add(FormatInt("hue", GetProp(entry, "Hue")));
                    props.Add(FormatInt("font", GetProp(entry, "Font") ?? 1));
                }
                else if (type == "LabelCropped")
                {
                    string labelText = ResolveGumpText(gump, GetProp(entry, "Text"));
                    props.Add(FormatString("text", labelText));
                    props.Add(FormatInt("hue", GetProp(entry, "Hue")));
                }
                else if (type == "Html")
                {
                    string htmlText = ResolveGumpText(gump, GetProp(entry, "Text"));
                    props.Add(FormatString("text", htmlText));
                    props.Add(FormatBool("hasBackground", GetProp(entry, "Background")));
                    props.Add(FormatBool("hasScrollbar", GetProp(entry, "Scrollbar")));
                }
                else if (type == "HtmlLocalized")
                {
                    props.Add(FormatInt("clilocId", GetProp(entry, "Number")));
                    object argsObj = GetProp(entry, "Args") ?? GetProp(entry, "Arguments");
                    props.Add(FormatString("args", argsObj != null ? argsObj.ToString() : ""));
                    props.Add(FormatInt("color", GetProp(entry, "Color")));
                    props.Add(FormatBool("hasBackground", GetProp(entry, "Background")));
                    props.Add(FormatBool("hasScrollbar", GetProp(entry, "Scrollbar")));
                }
                else if (type == "TextEntry")
                {
                    string initialText = ResolveGumpText(gump, GetProp(entry, "InitialText"));
                    props.Add(FormatInt("entryId", GetProp(entry, "EntryID")));
                    props.Add(FormatString("initialText", initialText));
                    props.Add(FormatInt("hue", GetProp(entry, "Hue")));
                    props.Add(FormatInt("maxLength", GetProp(entry, "Size") ?? GetProp(entry, "MaxLength") ?? 0));
                }
                else if (type == "Item")
                {
                    props.Add(FormatInt("itemId", GetProp(entry, "ItemID")));
                    props.Add(FormatInt("hue", GetProp(entry, "Hue")));
                }
                else if (type == "Tooltip")
                {
                    props.Add(FormatInt("clilocId", GetProp(entry, "Number")));
                    object argsObj = GetProp(entry, "Args");
                    props.Add(FormatString("args", argsObj != null ? argsObj.ToString() : ""));
                }

                List<string> nonEmptyProps = new List<string>();
                for (int i = 0; i < props.Count; i++)
                {
                    if (!string.IsNullOrEmpty(props[i]))
                        nonEmptyProps.Add(props[i]);
                }

                sb.Append(string.Join(",", nonEmptyProps.ToArray()));
                sb.Append("}}");
                return sb.ToString();
            }

            private static string ResolveCanonicalType(GumpEntry entry)
            {
                if (entry is GumpBackground) return "Background";
                if (entry is GumpImageTiled) return "ImageTiled";
                if (entry is GumpImage) return "Image";
                if (entry is GumpAlphaRegion) return "AlphaRegion";
                if (entry is GumpButton || entry is GumpImageTileButton) return "Button";
                if (entry is GumpCheck) return "Check";
                if (entry is GumpRadio) return "Radio";
                if (entry is GumpLabelCropped) return "LabelCropped";
                if (entry is GumpLabel) return "Label";
                if (entry is GumpHtmlLocalized) return "HtmlLocalized";
                if (entry is GumpHtml) return "Html";
                if (entry is GumpTextEntry || entry is GumpTextEntryLimited) return "TextEntry";
                if (entry is GumpItem) return "Item";
                if (entry is GumpTooltip) return "Tooltip";

                string name = entry.GetType().Name;
                if (name.StartsWith("Gump")) name = name.Substring(4);
                if (name == "TextEntryLimited") return "TextEntry";
                if (name == "ImageTileButton") return "Button";
                return name;
            }

            private static string ResolveGumpText(Gump gump, object textVal)
            {
                if (textVal == null) return "";
                if (textVal is string) return (string)textVal;
                if (textVal is int)
                {
                    int idx = (int)textVal;
                    try
                    {
                        if (gump != null && gump.Texts != null && idx >= 0 && idx < gump.Texts.Count)
                        {
                            return gump.Texts[idx] != null ? gump.Texts[idx] : "";
                        }
                    }
                    catch { }
                }
                return textVal.ToString();
            }

            private static string FormatInt(string key, object val)
            {
                if (val == null) return "";
                return "\"" + key + "\":" + val.ToString();
            }

            private static string FormatBool(string key, object val)
            {
                if (val == null) return "";
                bool b = false;
                if (val is bool) b = (bool)val;
                return "\"" + key + "\":" + (b ? "true" : "false");
            }

            private static string FormatString(string key, string val)
            {
                return "\"" + key + "\":\"" + EscapeJson(val != null ? val : "") + "\"";
            }

            private static int GetIntProp(object obj, string name, int fallback)
            {
                object val = GetProp(obj, name);
                if (val is int) return (int)val;
                if (val != null)
                {
                    int parsed;
                    if (int.TryParse(val.ToString(), out parsed))
                        return parsed;
                }
                return fallback;
            }

            private static object GetProp(object obj, string name)
            {
                if (obj == null) return null;
                Type t = obj.GetType();
                PropertyInfo p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
                if (p != null)
                {
                    try { return p.GetValue(obj, null); } catch { }
                }
                FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
                if (f != null)
                {
                    try { return f.GetValue(obj); } catch { }
                }
                FieldInfo fPrivate = t.GetField("m_" + name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
                if (fPrivate != null)
                {
                    try { return fPrivate.GetValue(obj); } catch { }
                }
                return null;
            }
        }

        private static string GetJsonValue(string json, string key)
        {
            string keyPat = "\"" + key + "\":\"";
            int idx = json.IndexOf(keyPat);
            if (idx == -1)
            {
                keyPat = "\"" + key + "\":";
                idx = json.IndexOf(keyPat);
                if (idx == -1) return string.Empty;
                int start = idx + keyPat.Length;
                int end = json.IndexOf(",", start);
                if (end == -1) end = json.IndexOf("}", start);
                if (end == -1) return string.Empty;
                return json.Substring(start, end - start).Trim('\"', ' ', '}');
            }
            else
            {
                int start = idx + keyPat.Length;
                int end = json.IndexOf("\"", start);
                if (end == -1) return string.Empty;
                return json.Substring(start, end - start);
            }
        }

        private static string EscapeJson(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            StringBuilder sb = new StringBuilder(input.Length + 8);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                switch (c)
                {
                    case '\"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private class LinkConnection
        {
            private TcpClient m_Client;
            private NetworkStream m_Stream;
            private bool m_IsAuthenticated;
            private byte[] m_Buffer = new byte[4096];
            private MemoryStream m_IncomingBuffer = new MemoryStream();
            private Account m_Account;
            private Mobile m_SubjectPlayer;

            public bool IsConnected { get { return m_Client != null && m_Client.Connected; } }
            public bool IsAuthenticated { get { return m_IsAuthenticated; } }
            public Account Account { get { return m_Account; } }
            public Mobile SubjectPlayer { get { return m_SubjectPlayer; } set { m_SubjectPlayer = value; } }

            public LinkConnection(TcpClient client)
            {
                m_Client = client;
                m_Stream = client.GetStream();
                m_Stream.BeginRead(m_Buffer, 0, m_Buffer.Length, new AsyncCallback(OnRead), null);
            }

            private void OnRead(IAsyncResult ar)
            {
                try
                {
                    int bytesRead = m_Stream.EndRead(ar);
                    if (bytesRead <= 0)
                    {
                        Disconnect();
                        return;
                    }

                    m_IncomingBuffer.Write(m_Buffer, 0, bytesRead);
                    ParsePackets();

                    if (IsConnected)
                    {
                        m_Stream.BeginRead(m_Buffer, 0, m_Buffer.Length, new AsyncCallback(OnRead), null);
                    }
                }
                catch
                {
                    Disconnect();
                }
            }

            private void ParsePackets()
            {
                byte[] data = m_IncomingBuffer.ToArray();
                int offset = 0;

                while (data.Length - offset >= 5)
                {
                    int length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data, offset));
                    if (length <= 0 || length > 10 * 1024 * 1024)
                    {
                        Disconnect();
                        return;
                    }

                    if (data.Length - offset - 4 < length)
                    {
                        break;
                    }

                    byte packetId = data[offset + 4];
                    string json = Encoding.UTF8.GetString(data, offset + 5, length - 1);
                    offset += 4 + length;

                    ProcessPacket(packetId, json);
                }

                if (offset > 0)
                {
                    byte[] remainder = new byte[data.Length - offset];
                    Array.Copy(data, offset, remainder, 0, remainder.Length);
                    m_IncomingBuffer = new MemoryStream();
                    m_IncomingBuffer.Write(remainder, 0, remainder.Length);
                }
            }

            private Mobile FindOnlineGM()
            {
                if (m_Account != null)
                {
                    for (int i = 0; i < m_Account.Length; i++)
                    {
                        Mobile mob = m_Account[i];
                        if (mob != null && mob.NetState != null)
                        {
                            return mob;
                        }
                    }
                }
                return null;
            }

            private void ProcessPacket(byte packetId, string json)
            {
                try
                {
                    if (packetId == 0x01) // AuthRequest
                    {
                        string username = GetJsonValue(json, "username");
                        string password = GetJsonValue(json, "password");

                        Account acct = Accounts.GetAccount(username) as Account;
                        if (acct != null && acct.CheckPassword(password) && acct.AccessLevel >= AccessLevel.Counselor)
                        {
                            m_IsAuthenticated = true;
                            m_Account = acct;

                            string resp = string.Format("{{\"success\":true,\"gmName\":\"{0}\"}}", EscapeJson(username));
                            SendPacket(0x81, resp);
                            Console.WriteLine(string.Format("[GumpForgeLink] Staff authenticated successfully: '{0}'", username));
                        }
                        else
                        {
                            string resp = "{\"success\":false,\"errorMessage\":\"Invalid credentials or insufficient staff level.\"}";
                            SendPacket(0x81, resp);
                            Disconnect();
                        }
                    }
                    else if (packetId == 0x02) // RequestTarget
                    {
                        if (m_IsAuthenticated)
                        {
                            LinkConnection self = this;
                            Timer.DelayCall(TimeSpan.Zero, new TimerCallback(delegate
                            {
                                Mobile gmChar = self.FindOnlineGM();
                                if (gmChar != null)
                                {
                                    gmChar.Target = new GumpForgeTarget(self);
                                    gmChar.SendMessage(0x5a, "Target a player to load their context (and any open gump), or target an item to capture its gump.");
                                }
                            }));
                        }
                    }
                    else if (packetId == 0x03) // TriggerDoubleClick
                    {
                        if (m_IsAuthenticated)
                        {
                            string pSerialStr = GetJsonValue(json, "playerSerial");
                            string iSerialStr = GetJsonValue(json, "itemSerial");
                            int pSerial = 0;
                            int iSerial = 0;
                            int.TryParse(pSerialStr, out pSerial);
                            int.TryParse(iSerialStr, out iSerial);

                            LinkConnection self = this;
                            Timer.DelayCall(TimeSpan.Zero, new TimerCallback(delegate
                            {
                                Mobile gmChar = self.FindOnlineGM();
                                Mobile subject = World.FindMobile(pSerial);
                                if (subject != null)
                                    self.SubjectPlayer = subject;

                                Item item = World.FindItem(iSerial);
                                if (item != null)
                                {
                                    CaptureAndSendItemGump(self, gmChar != null ? gmChar : subject, item);
                                }
                            }));
                        }
                    }
                    else if (packetId == 0x04) // RequestOpenGumps
                    {
                        if (m_IsAuthenticated)
                        {
                            string pSerialStr = GetJsonValue(json, "playerSerial");
                            int pSerial = 0;
                            int.TryParse(pSerialStr, out pSerial);

                            LinkConnection self = this;
                            Timer.DelayCall(TimeSpan.Zero, new TimerCallback(delegate
                            {
                                Mobile target = pSerial != 0 ? World.FindMobile(pSerial) : self.SubjectPlayer;
                                if (target == null || target.Deleted)
                                    target = self.FindOnlineGM();

                                if (target != null)
                                {
                                    List<Gump> openGumps = GetOpenGumps(target);
                                    self.SendPacket(0x85, BuildOpenGumpsListJson(target, openGumps));
                                }
                                else
                                {
                                    self.SendPacket(0x84, "{\"message\":\"No online player/GM found for open gump listing.\"}");
                                }
                            }));
                        }
                    }
                    else if (packetId == 0x05) // FetchOpenGump
                    {
                        if (m_IsAuthenticated)
                        {
                            string pSerialStr = GetJsonValue(json, "playerSerial");
                            string indexStr = GetJsonValue(json, "index");
                            string className = GetJsonValue(json, "className");
                            int pSerial = 0;
                            int gumpIndex = -1;
                            int.TryParse(pSerialStr, out pSerial);
                            int.TryParse(indexStr, out gumpIndex);

                            LinkConnection self = this;
                            Timer.DelayCall(TimeSpan.Zero, new TimerCallback(delegate
                            {
                                Mobile target = pSerial != 0 ? World.FindMobile(pSerial) : self.SubjectPlayer;
                                if (target == null || target.Deleted)
                                    target = self.FindOnlineGM();

                                if (target == null)
                                {
                                    self.SendPacket(0x84, "{\"message\":\"Target player is no longer available.\"}");
                                    return;
                                }

                                List<Gump> openGumps = GetOpenGumps(target);
                                Gump chosen = null;

                                if (gumpIndex >= 0 && gumpIndex < openGumps.Count)
                                {
                                    Gump candidate = openGumps[gumpIndex];
                                    if (string.IsNullOrEmpty(className) || candidate.GetType().Name == className)
                                        chosen = candidate;
                                }

                                if (chosen == null && !string.IsNullOrEmpty(className))
                                {
                                    for (int i = openGumps.Count - 1; i >= 0; i--)
                                    {
                                        if (openGumps[i].GetType().Name == className)
                                        {
                                            chosen = openGumps[i];
                                            break;
                                        }
                                    }
                                }

                                if (chosen != null)
                                {
                                    self.SendPacket(0x83, GumpSerializer.Serialize(chosen));
                                }
                                else
                                {
                                    self.SendPacket(0x84, "{\"message\":\"Requested gump is no longer open on that player.\"}");
                                    self.SendPacket(0x85, BuildOpenGumpsListJson(target, openGumps));
                                }
                            }));
                        }
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine(string.Format("[GumpForgeLink] Error processing packet: {0}", e.Message));
                }
            }

            public void SendPacket(byte packetId, string json)
            {
                try
                {
                    byte[] payload = Encoding.UTF8.GetBytes(json);
                    byte[] lengthPrefix = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(payload.Length + 1));

                    lock (m_Stream)
                    {
                        m_Stream.Write(lengthPrefix, 0, 4);
                        m_Stream.WriteByte(packetId);
                        m_Stream.Write(payload, 0, payload.Length);
                        m_Stream.Flush();
                    }
                }
                catch { }
            }

            private void Disconnect()
            {
                try { m_Client.Close(); } catch { }
                lock (m_Connections)
                {
                    m_Connections.Remove(this);
                }
            }
        }
    }
}
