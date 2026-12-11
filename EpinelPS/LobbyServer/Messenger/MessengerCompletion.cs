using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Messenger;

/// <summary>
/// Records MessageClear for conversations which were read to the end.
/// The client only calls /messenger/enter when it has no message for a
/// conversation yet. When the server already created the opener, reading is
/// reported through /messenger/proceed alone, so the final message is the only
/// evidence that the conversation was cleared.
/// </summary>
internal static class MessengerCompletion
{
    /// <summary>Maps each conversation to its final message. Branches always rejoin before the last row.</summary>
    internal static Dictionary<string, string> FinalMessageIds()
    {
        Dictionary<string, string> result = [];
        foreach (MessengerDialogRecord dialog in GameData.Instance.Messages.Values)
        {
            if (!string.IsNullOrEmpty(dialog.ConversationId) && !string.IsNullOrEmpty(dialog.Id))
                result[dialog.ConversationId] = dialog.Id;
        }
        return result;
    }

    /// <summary>
    /// Records the clear once if this message ends a conversation, then creates
    /// the conversations it unlocks. Returns true when a clear was recorded.
    /// </summary>
    internal static bool RecordIfFinished(User user, MessengerDialogRecord dialog)
    {
        // A server-created opener is not proof that anything was read.
        if (dialog.IsOpener || string.IsNullOrEmpty(dialog.ConversationId))
            return false;

        MessengerConditionTriggerRecord? condition = GameData.Instance.MessageConditions.Values
            .FirstOrDefault(item => item.Tid == dialog.ConversationId);
        if (condition == null)
            return false;

        string? finalId = GameData.Instance.Messages.Values
            .LastOrDefault(item => item.ConversationId == dialog.ConversationId)?.Id;
        if (finalId != dialog.Id)
            return false;

        lock (user)
        {
            using (GameContext context = GameContext.CreateNew())
            {
                if (context.Triggers.Any(trigger => trigger.UserId == user.ID &&
                    trigger.Type == Trigger.MessageClear && trigger.ConditionId == condition.Id))
                    return false;
            }

            user.AddTrigger(Trigger.MessageClear, 1, condition.Id);
            MessengerMessageCreator.CreateAllEligibleOpeners(user);
            // AddTrigger can create openers itself, which the call above does not count.
            JsonDb.Save();
        }

        Logging.WriteLine($"[Messenger] Finished: user={user.ID}, Tid={dialog.ConversationId}", LogType.Info);
        return true;
    }

    /// <summary>
    /// Adds the missing clear for conversations finished before completion was
    /// recorded by /messenger/proceed. Uses the time the final message was read,
    /// so old reading does not count towards today's missions. Safe to repeat.
    /// </summary>
    internal static int RestoreFinished(User user, IReadOnlyDictionary<string, string> finalMessageIds)
    {
        Dictionary<string, int> conditions = [];
        foreach (MessengerConditionTriggerRecord condition in GameData.Instance.MessageConditions.Values)
        {
            if (!string.IsNullOrEmpty(condition.Tid))
                conditions.TryAdd(condition.Tid, condition.Id);
        }

        lock (user)
        {
            using GameContext context = GameContext.CreateNew();
            if (!context.Users.Any(item => item.ID == user.ID))
                return 0;

            HashSet<int> cleared = [.. context.Triggers
                .Where(trigger => trigger.UserId == user.ID && trigger.Type == Trigger.MessageClear)
                .Select(trigger => trigger.ConditionId)];

            int restored = 0;
            foreach (NetMessage message in user.MessengerData.OrderBy(message => message.Seq))
            {
                if (!conditions.TryGetValue(message.ConversationId, out int conditionId) ||
                    !finalMessageIds.TryGetValue(message.ConversationId, out string? finalId) ||
                    finalId != message.MessageId ||
                    !GameData.Instance.Messages.TryGetValue(finalId, out MessengerDialogRecord? dialog) || dialog.IsOpener ||
                    !cleared.Add(conditionId))
                    continue;

                context.Triggers.Add(new TriggerModelNew
                {
                    UserId = user.ID,
                    Type = Trigger.MessageClear,
                    ConditionId = conditionId,
                    Value = 1,
                    // Messages store UTC; triggers store UTC+9.
                    CreatedAt = message.CreatedAt == 0 ? 0 : message.CreatedAt + TimeSpan.TicksPerHour * 9
                });
                restored++;
            }

            if (restored > 0)
                context.SaveChanges();
            return restored;
        }
    }
}
