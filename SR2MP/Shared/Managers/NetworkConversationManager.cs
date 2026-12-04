using Il2CppMonomiPark.SlimeRancher.Dialogue.CommStation;
using SR2MP.Packets.World;

namespace SR2MP.Shared.Managers;

internal static class NetworkConversationManager
{
    private static Dictionary<string, FixedConversation>? conversationsByName;

    // Some of the conversations found are unloaded later (back to the main menu and into the world
    // again). Asking a destroyed one for anything threw, and on a join that stopped the world data
    // halfway, so the player who joined missed everything sent after the conversations.
    private static Dictionary<string, FixedConversation> ConversationsByName
    {
        get
        {
            if (conversationsByName != null && AllAlive(conversationsByName))
                return conversationsByName;

            conversationsByName = new Dictionary<string, FixedConversation>();
            foreach (var conversation in Resources.FindObjectsOfTypeAll<FixedConversation>())
            {
                if (conversation)
                    conversationsByName[conversation.name] = conversation;
            }

            return conversationsByName;
        }
    }

    private static bool AllAlive(Dictionary<string, FixedConversation> conversations)
    {
        foreach (var conversation in conversations.Values)
        {
            if (!conversation)
                return false;
        }

        return true;
    }

    private static FixedConversation? FindConversation(string name)
        => ConversationsByName.TryGetValue(name, out var conversation) ? conversation : null;
    
    internal static void SendConversationPlayed(string conversationName)
        => Main.SendToAllOrServer(new ConversationPlayedPacket { ConversationName = conversationName });
    
    internal static void ApplyConversationPlayed(string conversationName)
    {
        var conversation = FindConversation(conversationName);
        if (conversation?.HasBeenPlayed() != false)
            return;

        HandlingPacket = true;
        conversation.RecordPlayed();
        HandlingPacket = false;
    }
    
    internal static List<string?> GetPlayedConversations()
    {
        var names = new List<string?>();

        foreach (var (name, conversation) in ConversationsByName)
            if (conversation && conversation.HasBeenPlayed())
                names.Add(name);

        return names;
    }
}
