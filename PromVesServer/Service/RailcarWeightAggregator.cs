using PromVesServer.Models;

namespace PromVesServer.Service
{
    // Собирает результаты боковых сторон одного вагона и считает общий вес.
    // Набор поддерживаемых идентификаторов инициализируется после чтения
    // GeneralConfigurator для конкретного протокола.
    public class RailcarWeightAggregator
    {
        private static readonly TimeSpan GroupingWindow = TimeSpan.FromSeconds(10);

        private readonly ILogger<RailcarWeightAggregator> _logger;
        private readonly RailcarWeightStorageService _storage;
        private readonly object _lock = new();
        private readonly List<PendingRailcar> _pendingRailcars = [];
        private HashSet<int> _supportedPortIds = [];
        private HashSet<int> _activePortIds = [];
        private long _nextNumber = 1;

        public RailcarWeightAggregator(
            ILogger<RailcarWeightAggregator> logger,
            RailcarWeightStorageService storage)
        {
            _logger = logger;
            _storage = storage;
        }

        // Инициализирует набор поддерживаемых логических идентификаторов
        // в зависимости от протокола из GeneralConfigurator.
        // Для обычных протоколов используются Id из ConfigPort.json.
        // Для DigitalSensor идентификаторы формируются как 1..Quantity.
        public void InitializeSupportedPortIds(
            string protocol,
            IEnumerable<int> configuredPortIds,
            int quantity = 0)
        {
            HashSet<int> supportedPortIds = protocol == "DigitalSensor"
                ? Enumerable.Range(1, quantity).ToHashSet()
                : configuredPortIds.ToHashSet();

            if (supportedPortIds.Count == 0)
            {
                throw new ArgumentException(
                    "Для выбранного протокола не настроен ни один порт или датчик");
            }

            lock (_lock)
            {
                _supportedPortIds = supportedPortIds;
                _activePortIds.Clear();
                _pendingRailcars.Clear();
            }
        }

        // Сохраняет список реально подключённых портов.
        // Вызывается один раз при запуске ScaleServer после чтения ConfigPort.json.
        // Порты, отсутствующие в этом списке, считаются неиспользуемыми и получают
        // в результате нулевой вес.
        public void SetActivePorts(IEnumerable<int> portIds)
        {
            var activePortIds = portIds.ToHashSet();
            if (activePortIds.Count == 0 ||
                activePortIds.Any(portId => !_supportedPortIds.Contains(portId)))
            {
                throw new ArgumentException(
                    "Указаны COM-порты, отсутствующие в конфигурации выбранного протокола",
                    nameof(portIds));
            }

            lock (_lock)
            {
                _activePortIds = activePortIds;
                _pendingRailcars.Clear();
            }
        }

        // Настраивает количество логических цифровых датчиков.
        // Датчики нумеруются от 1 до Quantity независимо от количества
        // физических COM-портов, через которые они опрашиваются.
        public void SetActiveSensorCount(int quantity)
        {
            if (quantity < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(quantity),
                    "Количество цифровых датчиков должно быть больше нуля");
            }

            var sensorIds = Enumerable.Range(1, quantity).ToHashSet();
            if (!_supportedPortIds.SetEquals(sensorIds))
            {
                throw new InvalidOperationException(
                    "Набор цифровых датчиков не был инициализирован из GeneralConfigurator");
            }

            lock (_lock)
            {
                _activePortIds = sensorIds;
                _pendingRailcars.Clear();
            }
        }

        // Список завершённых вагонов. Возвращается копия, чтобы внешний код
        // не мог изменить внутреннее состояние агрегатора.
        public IReadOnlyList<RailcarWeightResult> GetRailcars()
        {
            lock (_lock)
            {
                return _storage.GetAll();
            }
        }

        // Получает результат одной стороны от DynamicWeightCalculator.
        public void AddMeasurement(DynamicWeightResult measurement)
        {
            RailcarWeightResult? completedRailcar = null;

            lock (_lock)
            {
                if (!_supportedPortIds.Contains(measurement.PortId))
                {
                    _logger.LogWarning(
                        "Результат неизвестного COM-порта {PortId} пропущен",
                        measurement.PortId);
                    return;
                }

                if (!_activePortIds.Contains(measurement.PortId))
                {
                    _logger.LogWarning(
                        "Результат неактивного COM-порта {PortId} пропущен",
                        measurement.PortId);
                    return;
                }

                RemoveExpiredGroups(measurement.StartTime);

                var pending = FindGroup(measurement);
                if (pending == null)
                {
                    pending = new PendingRailcar(measurement.StartTime);
                    _pendingRailcars.Add(pending);
                }

                // Повторный результат того же порта не должен заменить уже
                // принятую сторону и смешать два прохода вагона.
                if (pending.SensorWeights.ContainsKey(measurement.PortId))
                {
                    _logger.LogWarning(
                        "Повторный результат порта {PortId} пропущен при сборе вагона",
                        measurement.PortId);
                    return;
                }

                pending.SensorWeights[measurement.PortId] = measurement.PeakWeight;
                pending.StartTime = pending.StartTime < measurement.StartTime
                    ? pending.StartTime
                    : measurement.StartTime;
                pending.EndTime = pending.EndTime > measurement.EndTime
                    ? pending.EndTime
                    : measurement.EndTime;

                // Нулевой результат активного порта делает всю группу недействительной.
                // Неактивный порт не передаст результат и не участвует в проверке
                // полноты группы: его боковая сторона будет заполнена нулём.
                if (measurement.PeakWeight <= 0)
                {
                    pending.HasInvalidWeight = true;
                }

                if (pending.SensorWeights.Count == _activePortIds.Count)
                {
                    _pendingRailcars.Remove(pending);

                    if (!pending.HasInvalidWeight)
                    {
                        completedRailcar = CreateRailcarResult(pending);
                        _storage.Add(completedRailcar);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Результат вагона отброшен: один из портов передал нулевой вес");
                    }
                }
            }

            if (completedRailcar != null)
            {
                _logger.LogInformation(
                    "Вагон распознан. Датчики: {SensorWeights}. Общий вес: {TotalWeight} кг",
                    string.Join(", ", completedRailcar.SensorWeights.Select(
                        sensor => $"{sensor.Key}={sensor.Value} кг")),
                    completedRailcar.TotalWeight);
            }
        }

        private PendingRailcar? FindGroup(DynamicWeightResult measurement)
        {
            return _pendingRailcars
                .Where(group => !group.SensorWeights.ContainsKey(measurement.PortId))
                .Where(group => Math.Abs((group.StartTime - measurement.StartTime).TotalSeconds)
                    <= GroupingWindow.TotalSeconds)
                .OrderBy(group => Math.Abs((group.StartTime - measurement.StartTime).Ticks))
                .FirstOrDefault();
        }

        private void RemoveExpiredGroups(DateTime currentStartTime)
        {
            var expiredGroups = _pendingRailcars
                .Where(group => currentStartTime - group.StartTime > GroupingWindow)
                .ToList();

            foreach (var group in expiredGroups)
            {
                _pendingRailcars.Remove(group);
                _logger.LogWarning(
                    "Результат вагона отброшен: получены не все активные COM-порты");
            }
        }

        private RailcarWeightResult CreateRailcarResult(PendingRailcar pending)
        {
            // Округляем показания всех датчиков, не ограничивая их количество.
            var sensorWeights = pending.SensorWeights
                .ToDictionary(sensor => sensor.Key, sensor => Math.Truncate(sensor.Value));

            return new RailcarWeightResult
            {
                SensorWeights = sensorWeights,
                TotalWeight = sensorWeights.Values.Sum(),
                StartTime = pending.StartTime,
                EndTime = pending.EndTime
            };
        }

        private sealed class PendingRailcar
        {
            public PendingRailcar(DateTime startTime)
            {
                StartTime = startTime;
                EndTime = startTime;
            }

            public Dictionary<int, decimal> SensorWeights { get; } = [];
            public DateTime StartTime { get; set; }
            public DateTime EndTime { get; set; }
            public bool HasInvalidWeight { get; set; }
        }
    }
}
