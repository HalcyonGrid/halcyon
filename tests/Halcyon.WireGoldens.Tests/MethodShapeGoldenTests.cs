using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// One request and one answer for every grid-internal XML-RPC method that a Halcyon process serves or calls and that has no handler test of its own here (Golden/methods/shape-*).
    /// These are synthetic payloads: they prove that the value types the methods use (strings for ids, ports and handles, integers for counts, a boolean, a double, base64, a date, arrays
    /// of structs, non-ASCII text and XML escapes) and the request and answer envelopes go through <c>XmlRpcWire</c> as recorded, and they are not any one method's wire. Some member names
    /// and types differ from what the real code sends (for example <c>login_to_simulator</c> to the messaging server, <c>logout_of_simulator</c>, <c>get_presence_info_bulk</c>,
    /// <c>get_avatar_appearance</c>, <c>update_avatar_appearance</c>, <c>get_user_friend_list</c>, <c>grid_instant_message</c>). The per-method evidence is the differential tap over the
    /// whole unit suite on XmlRpcCore 3.2 and 4.0 (60 direction and method keys, no structural difference) together with the library goldens, which cover every value type those
    /// messages use. The bytes are what <c>Send</c> and <c>SerializeToUtf8</c> write; what a handler does with a request is for its own tests. The handler-driven ones are
    /// <see cref="GridServerGoldenTests"/> (Golden/methods/grid-*) and the viewer login (<see cref="LoginGoldenTests"/>).
    /// </summary>
    [TestFixture]
    public class MethodShapeGoldenTests
    {
        private const string Agent = "11111111-2222-4333-8444-555555555555";
        private const string Friend = "66666666-7777-4888-9999-aaaaaaaaaaaa";
        private const string Region = "bbbbbbbb-cccc-4ddd-8eee-ffffffffffff";
        private const string Session = "01234567-89ab-4cde-8f01-23456789abcd";

        private static OrderedDictionary S(params object[] kv) { return ValueCases.Struct(kv); }
        private static ArrayList A(params object[] items) { return ValueCases.Array(items); }

        private static IEnumerable<object[]> Shapes()
        {
            // The message server and the user server.
            yield return Shape("login_to_simulator", S("agent_id", Agent, "session_id", Session, "region_handle", "1099511628032000", "firstname", "Test", "lastname", "Résident",
                "circuit_code", 1234567, "caps_path", "abcdef", "first_name", "Test"), S("responsestring", "TRUE"));
            yield return Shape("logout_of_simulator", S("avatar_uuid", Agent, "region_handle", "1099511628032000", "region_uuid", Region, "position_x", "128", "position_y", "128", "position_z", "21.5"), S());
            // what a 10.1 region sends (the real member names; session_id is the optional addition): a 10.0.x user server ignores the member it does not know, a 10.1 one ends that session only
            yield return Shape("logout_of_simulator-with-session", S("avatar_uuid", Agent, "region_uuid", Region, "region_handle", "1099511628032000", "region_pos_x", "128", "region_pos_y", "128", "region_pos_z", "21.5",
                "lookat_x", "0", "lookat_y", "1", "lookat_z", "0", "session_id", Session), S());
            yield return Shape("get_presence_info_bulk", S("uuids", A(Agent, Friend)), S("lookup_status", true, "presence", A(S("uuid", Agent, "online", true, "region_handle", "1099511628032000"))));
            yield return Shape("process_region_shutdown", S("region_handle", "1099511628032000", "region_uuid", Region), S("responsestring", "TRUE"));
            yield return Shape("region_startup", S("RegionUUID", Region, "RegionHandle", "1099511628032000", "sim_ip", "10.0.0.1", "http_port", "9000", "region_name", "Café & <Co>"), S("responsestring", "TRUE"));
            yield return Shape("region_shutdown", S("RegionUUID", Region, "RegionHandle", "1099511628032000"), S("responsestring", "TRUE"));
            yield return Shape("agent_location", S("agentid", Agent, "regionid", Region, "regionhandle", "1099511628032000", "currentpos", "<128, 128, 21.5>"), S("responsestring", "TRUE"));
            // what a 10.1 region sends the messaging server, which passes it on whole (the real member names; SessionID is the optional addition): a 10.0.x messaging server and user server pass on or ignore a member they do not know
            yield return Shape("agent_location-with-session", S("AgentID", Agent, "RegionUUID", Region, "RegionHandle", "1099511628032000", "SessionID", Session), S("responsestring", "TRUE"));
            yield return Shape("agent_leaving", S("agentid", Agent, "regionid", Region, "regionhandle", "1099511628032000"), S("responsestring", "TRUE"));
            yield return Shape("agent_held", S("agent_id", Agent, "session_id", Session, "region_handle", "1099511628032000", "time_left_ms", "18000"), S("result", "ok"));
            yield return Shape("agent_session_ended", S("agent_id", Agent, "session_id", Session, "region_handle", "1099511628032000", "message", "Your viewer did not reach the region your vehicle had gone into in time, so you were logged out. Please log in again."), S("result", "ok"));
            yield return Shape("agent_change_region", S("agentid", Agent, "sessionid", Session, "regionid", Region, "regionhandle", "1099511628032000", "currentPos", "<1, 2, 3>", "fromuri", "http://10.0.0.1:9000/"),
                S("responsestring", "TRUE"));
            yield return Shape("presence_update", S("agent_id", Agent, "session_id", Session, "online", true), S("responsestring", "TRUE"));
            yield return Shape("check_auth_session", S("avatar_uuid", Agent, "session_id", Session), S("auth_session", "TRUE"));
            yield return Shape("hg_new_auth_key", S("userID", Agent, "authKey", Session), S("responsestring", "TRUE"));
            yield return Shape("get_grid_info", S(), S("gridname", "Test Grid", "gridnick", "test", "login", "http://login.example:8002/", "welcome", "http://example/welcome", "platform", "Halcyon"));
            yield return Shape("get_avatar_picker_avatar", S("queryid", Session, "avquery", "Tes"), S("queryid", Session, "avcount", 2, "avatars", A(S("UUID", Agent, "firstname", "Test", "lastname", "One"), S("UUID", Friend, "firstname", "Test", "lastname", "Two"))));
            yield return Shape("update_user_current_region", S("avatar_id", Agent, "region_uuid", Region, "region_handle", "1099511628032000"), S("returnString", "TRUE"));
            yield return Shape("update_user_current_region-with-session", S("avatar_id", Agent, "region_uuid", Region, "region_handle", "1099511628032000", "session_id", Session), S("returnString", "TRUE"));
            yield return Shape("update_user_profile", S("avatar_uuid", Agent, "AboutText", "About ☃ & more", "FLAboutText", "", "ImageID", Session, "FLImageID", Session, "profileURL", "http://example/p",
                "partner", Friend, "home_pos_x", "128", "home_pos_y", "128", "home_pos_z", "21.5", "home_look_x", "1", "home_look_y", "0", "home_look_z", "0", "home_region", "1099511628032000",
                "home_region_id", Region, "god_level", 0, "user_flags", 0, "custom_type", ""), S("returnString", "TRUE"));
            yield return Shape("get_user_preferences", S("userId", Agent), S("listedInDirectory", true, "recvIMsViaEmail", false));
            yield return Shape("save_user_preferences", S("userId", Agent, "listedInDirectory", true, "recvIMsViaEmail", false), S("returnString", "TRUE"));
            yield return Shape("get_avatar_appearance", S("owner", Agent), S("owner", Agent, "serial", 3, "visual_params", new byte[] { 0, 1, 2, 250, 255 }, "texture", "AAECAw==", "wearables", A(S("item", Friend, "asset", Session))));
            yield return Shape("get_bot_outfit", S("owner", Agent, "outfitName", "Party"), S("owner", Agent, "serial", 1, "visual_params", new byte[] { 9, 8, 7 }));
            yield return Shape("update_avatar_appearance", S("owner", Agent, "serial", 4, "visual_params", new byte[] { 1, 2, 3 }), S("returnString", "TRUE"));
            yield return Shape("add_bot_outfit", S("owner", Agent, "outfitName", "Party", "maxOutfits", 10, "serial", 1), S("returnString", "TRUE"));
            yield return Shape("remove_bot_outfit", S("userID", Agent, "outfitName", "Party"), S("returnString", "TRUE"));
            yield return Shape("get_bot_outfits_by_owner", S("userID", Agent), S("returnString", "TRUE", "outfits", A("Party", "Work")));
            yield return Shape("get_cached_baked_textures", S("avatar_id", Agent, "wearable_hashes", A(Session, Region)), S("returnString", "TRUE", "textures", A(S("texture_index", 8, "texture_id", Session))));
            yield return Shape("set_cached_baked_textures", S("avatar_id", Agent, "textures", A(S("texture_index", 8, "texture_id", Session, "hash", Region))), S("returnString", "TRUE"));
            yield return Shape("add_new_user_friend", S("ownerID", Agent, "friendID", Friend, "friendPerms", 3), S("returnString", "TRUE"));
            yield return Shape("remove_user_friend", S("ownerID", Agent, "friendID", Friend), S("returnString", "TRUE"));
            yield return Shape("update_user_friend_perms", S("ownerID", Agent, "friendID", Friend, "friendPerms", 7), S("returnString", "TRUE"));
            yield return Shape("get_user_friend_list", S("ownerID", Agent), A(S("FriendID", Friend, "FriendPerms", 3, "OwnerID", Agent), S("FriendID", Session, "FriendPerms", 1, "OwnerID", Agent)));

            // The regions: what the grid and user server and other regions call on them.
            yield return Shape("logoff_user", S("agent_id", Agent, "region_secret", Session, "regionhandle", "1099511628032000", "message", "Logged in elsewhere – café"), S("success", "TRUE"));
            yield return Shape("expect_user", S("agent_id", Agent, "session_id", Session, "circuit_code", 1234567, "firstname", "Test", "lastname", "One", "startpos_x", "128.5", "startpos_y", "128.5",
                "startpos_z", "21.5", "caps_path", "abcdef", "region_uuid", Region, "regionhandle", "1099511628032000"), S("success", "TRUE"));
            yield return Shape("grid_instant_message", S("from_agent_id", Agent, "to_agent_id", Friend, "dialog", 0, "from_group", false, "from_agent_name", "Test One", "message", "Hello ☃ <b>&amp;</b>",
                "imSessionID", Session, "offline", 0, "Position", "<1, 2, 3>", "ParentEstateID", 1, "RegionID", Region, "timestamp", 1700000000, "binary_bucket", "AAEC"), S("success", "TRUE"));
            yield return Shape("land_data", S("x", 128, "y", 128, "region_handle", "1099511628032000"), S("LocalID", 5, "Name", "Parcel", "Desc", "", "Area", 4096, "AuctionID", 0, "Flags", 1, "GlobalID", Session,
                "OwnerID", Agent, "SalePrice", 0, "SnapshotID", Session, "UserLocation", "<1, 2, 3>", "SimAccess", 21));
            yield return Shape("terminate_friend", S("agent_id", Agent, "friend_id", Friend), S("success", "TRUE"));
            yield return Shape("presence_update_bulk", S("agents", A(Agent, Friend), "online", true), S("success", "TRUE"));
            yield return Shape("concierge_update_welcome", S("password", "pw", "region", Region, "welcome", "Welcome ☃"), S("success", true, "error", ""));
            yield return Shape("llRemoteData", S("Channel", Session, "IntValue", "5", "StringValue", "text & <more>"), S("Channel", Session, "StringValue", "reply", "IntValue", "6"));
            yield return Shape("llRemoteData-double-and-date", S("Channel", Session, "IntValue", "5", "StringValue", "x"), S("Value", 1.5d, "When", ValueCases.When, "Big", int.MaxValue));
        }

        private static object[] Shape(string method, object request, object answer)
        {
            return new[] { method, request, answer };
        }

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (object[] shape in Shapes())
            {
                yield return new TestCaseData(shape[0], shape[1], shape[2]).SetName("Shape_" + shape[0]);
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void TheRequestAndTheAnswerAreWrittenAndReadAsRecorded(string method, object request, object answer)
        {
            Golden.UseTheProcessCulture();
            MethodWire.Exchange("shape-" + method, MethodWire.Sent(method.Split('-')[0], request), MethodWire.Answer(LibraryShim.Ok(answer)));
        }
    }
}
