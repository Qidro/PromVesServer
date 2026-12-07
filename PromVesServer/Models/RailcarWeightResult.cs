using System.Collections.Generic;

namespace PromVesServer.Models
{
    // Итоговый результат взвешивания одного вагона.
    // Количество датчиков определяется конфигурацией конкретного протокола.
    public class RailcarWeightResult
    {
        // Вес каждого датчика. Ключ — логический идентификатор датчика.
        public IReadOnlyDictionary<int, decimal> SensorWeights { get; init; } =
            new Dictionary<int, decimal>();

        // Общий вес вагона: сумма показаний всех датчиков.
        public decimal TotalWeight { get; init; }

        // Время начала и окончания прохода вагона.
        public DateTime StartTime { get; init; }
        public DateTime EndTime { get; init; }
    }
}
