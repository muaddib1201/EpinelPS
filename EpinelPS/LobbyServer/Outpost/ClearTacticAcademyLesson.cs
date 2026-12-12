using EpinelPS.Data;
using EpinelPS.LobbyServer.Mission;

namespace EpinelPS.LobbyServer.Outpost;

[GameRequest("/outpost/tactic/clearlesson")]
public class ClearTacticAcademyLesson : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqTacticAcademyClearLesson req = await ReadData<ReqTacticAcademyClearLesson>();
        User user = GetUser();

        var response = MissionProgressDelivery.Apply(user, () => ClearLesson(user, req));
        await WriteDataAsync(response);
    }

    private static ResTacticAcademyClearLesson ClearLesson(User user, ReqTacticAcademyClearLesson req)
    {
        ResTacticAcademyClearLesson response = new()
        {
            ClearLessonTid = req.LessonTid
        };

        if (user.CompletedTacticAcademyLessons.Contains(req.LessonTid)) return response;
        TacticAcademyFunctionRecord x = GameData.Instance.GetTacticAcademyLesson(req.LessonTid);

        if (user.CanSubtractCurrency((CurrencyType)x.CurrencyId, x.CurrencyValue))
        {
            user.SubtractCurrency((CurrencyType)x.CurrencyId, x.CurrencyValue);

            user.CompletedTacticAcademyLessons.Add(req.LessonTid);

            ProcessLessonReward(user, x);

            foreach (KeyValuePair<CurrencyType, long> currency in user.Currency)
            {
                response.Currencies.Add(new NetUserCurrencyData() { Type = (int)currency.Key, Value = currency.Value });
            }
        }
        else
        {
            Console.WriteLine($"User {user.ID} tried to clear lesson {req.LessonTid} without enough currency");
        }
        return response;
    }

    private static void ProcessLessonReward(User user, TacticAcademyFunctionRecord r)
    {
        if (r.LessonReward == null)
        {
            Console.WriteLine("Warning: lesson_reward shouldnt be null");
            return;
        }

        if (r.LessonType == LessonType.OutpostBattle)
        {
            foreach (var item in r.LessonReward)
            {
                if (item.LessonRewardId != 0 && item.LessonRewardValue != 0)
                {
                    user.OutpostBuffs.GetPercentages((CurrencyType)item.LessonRewardId).Add(item.LessonRewardValue);
                }
            }
        }
        else if (r.LessonType == LessonType.SynchroDevice)
        {
            // Each Synchro Device lesson opens 5 more synchro slots.
            int slotsToAdd = r.LessonReward.Sum(item => item.LessonRewardValue);
            for (int i = 0; i < slotsToAdd; i++)
                EpinelPS.LobbyServer.Character.SynchroAddSlot.AppendSlot(user);
        }
        else
        {
            Console.WriteLine("Warning: unknown lesson type: " + r.LessonType);
        }
    }
}
