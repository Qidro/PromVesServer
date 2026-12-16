using System.Text.Json.Serialization;

namespace PromVesServer.Models
{
    // Коэффициенты динамического взвешивания для отдельных COM-портов
    // или пар цифровых датчиков.
    public class DynamicCoefficientSettings
    {
        // Коэффициент первого источника или пары датчиков 1-2.
        [JsonPropertyName("DynamicCoefficient1")]
        public decimal DynamicCoefficient1 { get; set; } = 1m;

        // Коэффициент второго источника или пары датчиков 3-4.
        [JsonPropertyName("DynamicCoefficient2")]
        public decimal DynamicCoefficient2 { get; set; } = 1m;

        // Коэффициент третьего источника или пары датчиков 5-6.
        [JsonPropertyName("DynamicCoefficient3")]
        public decimal DynamicCoefficient3 { get; set; } = 1m;

        // Коэффициент четвёртого источника или пары датчиков 7-8.
        [JsonPropertyName("DynamicCoefficient4")]
        public decimal DynamicCoefficient4 { get; set; } = 1m;

        // Коэффициент пятого источника.
        [JsonPropertyName("DynamicCoefficient5")]
        public decimal DynamicCoefficient5 { get; set; } = 1m;

        // Коэффициент шестого источника.
        [JsonPropertyName("DynamicCoefficient6")]
        public decimal DynamicCoefficient6 { get; set; } = 1m;

        // Общий коэффициент сглаживания изменения текущего веса.
        [JsonPropertyName("DeviationCoefficient")]
        public decimal DeviationCoefficient { get; set; } = 0.25m;

        // Возвращает коэффициент по порядковому номеру источника.
        // Если номер не настроен, используется нейтральный коэффициент 1.
        public decimal GetCoefficient(int sourceNumber)
        {
            return sourceNumber switch
            {
                1 => DynamicCoefficient1,
                2 => DynamicCoefficient2,
                3 => DynamicCoefficient3,
                4 => DynamicCoefficient4,
                5 => DynamicCoefficient5,
                6 => DynamicCoefficient6,
                _ => 1m
            };
        }
    }

    public class DynamicSettingsConfiguration
    {
        [JsonPropertyName("DynamicSetting")]
        public List<DynamicCoefficientSettings> DynamicSetting { get; set; } = new();
    }
}
