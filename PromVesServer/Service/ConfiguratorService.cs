using PromVesServer.Models;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static PromVesServer.Models.SerialPortBoardSettingsModel;

namespace PromVesServer.Service
{
    public class ConfiguratorService
    {
        private readonly ILogger<ConfiguratorService> _logger;
        public ConfiguratorService(ILogger<ConfiguratorService> logger) 
        {
            _logger = logger;
        }

        /// <summary>
        /// Загружает четыре коэффициента динамического взвешивания
        /// из ConfigDynamic.json.
        /// При отсутствии или повреждении файла возвращает коэффициенты 1.
        /// </summary>
        public DynamicCoefficientSettings LoadDynamicCoefficients()
        {
            // Все конфигурационные файлы хранятся в каталоге Configuration.
            string filePath = Path.Combine(
                AppContext.BaseDirectory,
                "Configuration",
                "ConfigDynamic.json");

            try
            {
                // Проверяем наличие файла до попытки чтения.
                if (!File.Exists(filePath))
                {
                    throw new FileNotFoundException(
                        $"Файл конфигурации не найден: {filePath}",
                        filePath);
                }

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };

                string json = File.ReadAllText(filePath);
                var configuration = JsonSerializer.Deserialize<DynamicSettingsConfiguration>(json, options);

                if (configuration?.DynamicSetting is not { Count: > 0 })
                {
                    throw new InvalidDataException(
                        $"В файле конфигурации отсутствует непустая секция DynamicSetting: {filePath}");
                }

                var coefficients = configuration.DynamicSetting[0];
                _logger.LogInformation(
                    "Коэффициенты динамического взвешивания загружены: {Coefficient1}, {Coefficient2}, {Coefficient3}, {Coefficient4}, {Coefficient5}, {Coefficient6}. Коэффициент отклонения: {DeviationCoefficient}",
                    coefficients.DynamicCoefficient1,
                    coefficients.DynamicCoefficient2,
                    coefficients.DynamicCoefficient3,
                    coefficients.DynamicCoefficient4,
                    coefficients.DynamicCoefficient5,
                    coefficients.DynamicCoefficient6,
                    coefficients.DeviationCoefficient);
                return coefficients;
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError($"Файл не найден {filePath}: {ex.Message}");
                return new DynamicCoefficientSettings();
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(
                    $"Нет доступа к файлу конфигурации {filePath}: {ex.Message}");
                return new DynamicCoefficientSettings();
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(
                    $"Директория не найдена {filePath}: {ex.Message}");
                return new DynamicCoefficientSettings();
            }
            catch (IOException ex)
            {
                _logger.LogError(
                    $"Ошибка ввода-вывода при работе с файлом {filePath}: {ex.Message}");
                return new DynamicCoefficientSettings();
            }
            catch (InvalidDataException ex)
            {
                _logger.LogError(
                    $"Некорректные данные конфигурации {filePath}: {ex.Message}");
                return new DynamicCoefficientSettings();
            }
            catch (Exception ex)
            {
                // При любой непредвиденной ошибке сохраняем работоспособность
                // сервиса и используем нейтральный коэффициент 1.
                _logger.LogError(
                    ex,
                    "Не удалось открыть конфигурацию динамического коэффициента {FilePath}. Используется коэффициент 1",
                    filePath);
                return new DynamicCoefficientSettings();
            }
        }

        //получение глпаной конфигурации
        public ServiceResult<GeneralConfiguratorModel> GetConfigProtocol()
        {
            //var json = File.ReadAllText("GeneralConfigurator.json");

            //var root = JsonSerializer.Deserialize<GeneralConfiguratorRoot>(json);

            //GeneralConfiguratorModel model = root.GeneralConfigurator;
            try
            {
                //название файла
                const string fileName = "GeneralConfigurator.json";

                string filePath = Path.Combine(
                    AppContext.BaseDirectory,
                    "Configuration",
                    fileName
                );

                // Проверяем существование файла
                if (!File.Exists(filePath))
                {
                    throw new FileNotFoundException(
                        $"Файл конфигурации не найден: {filePath}",
                        filePath);
                }

                // Читаем JSON из файла
                string json = File.ReadAllText(filePath);

                if (string.IsNullOrWhiteSpace(json))
                {
                    throw new InvalidDataException(
                        $"Файл конфигурации пуст: {filePath}");
                }

                // Десериализуем JSON
                GeneralConfiguratorRoot? root;

                try
                {
                    root = JsonSerializer.Deserialize<GeneralConfiguratorRoot>(json);
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException(
                        $"Ошибка десериализации JSON в файле: {filePath}. " +
                        $"Строка: {ex.LineNumber}, позиция: {ex.BytePositionInLine}.",
                        ex);
                }

                // Проверяем результат десериализации
                if (root == null)
                {
                    throw new InvalidDataException(
                        $"Не удалось десериализовать конфигурацию из файла: {filePath}");
                }

                // Проверяем наличие GeneralConfigurator
                if (root.GeneralConfigurator == null)
                {
                    throw new InvalidDataException(
                        $"В файле {filePath} отсутствует секция 'GeneralConfigurator'.");
                }

                // Получаем модель
                GeneralConfiguratorModel model = root.GeneralConfigurator;
                return ServiceResult<GeneralConfiguratorModel>.Ok(model);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError($"Файл не найден: {ex.Message}");
                return ServiceResult<GeneralConfiguratorModel>.Fail(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(
                    $"Нет доступа к файлу конфигурации: {ex.Message}");
                return ServiceResult<GeneralConfiguratorModel>.Fail(ex.Message);
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(
                    $"Директория не найдена: {ex.Message}");
                return ServiceResult<GeneralConfiguratorModel>.Fail(ex.Message);
            }
            catch (IOException ex)
            {
                _logger.LogError(
                    $"Ошибка ввода-вывода при работе с файлом: {ex.Message}");
                return ServiceResult<GeneralConfiguratorModel>.Fail(ex.Message);
            }
            catch (InvalidDataException ex)
            {
                _logger.LogError(
                    $"Некорректные данные конфигурации: {ex.Message}");
                return ServiceResult<GeneralConfiguratorModel>.Fail(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    $"Непредвиденная ошибка при загрузке конфигурации: {ex.Message}");

                //Console.WriteLine($"Тип ошибки: {ex.GetType().FullName}");
                //Console.WriteLine($"StackTrace: {ex.StackTrace}");
                return ServiceResult<GeneralConfiguratorModel>.Fail(ex.Message);
            }
        }

        //метод получения настроек для протокола ModbusTcp
        public async Task<ServiceResult<List<ModbusTcpSettingModel>>> GetModbusTcpSettingAsync()
        {
            try
            {
                const string fileName = "ConfigModbusTcp.json";

                string filePath = Path.Combine(
                    AppContext.BaseDirectory,
                    "Configuration",
                    fileName
                );
                //считываем файл
                string json = await File.ReadAllTextAsync(filePath);

                ModbusTcpSettingRoot config =
                    JsonSerializer.Deserialize<ModbusTcpSettingRoot>(json)
                    ?? new ModbusTcpSettingRoot();
                foreach (var setting in config.ModbusTcpSetting)
                {
                    _logger.LogDebug($"Id: {setting.Id}");
                    _logger.LogDebug($"IP: {setting.NportIp}");
                    _logger.LogDebug($"Port: {setting.NportPort}");
                    _logger.LogDebug($"SlaveId: {setting.SlaveId}");
                }
                return ServiceResult<List<ModbusTcpSettingModel>>.Ok(config.ModbusTcpSetting);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError($"Файл не найден: {ex.Message}");
                return ServiceResult<List<ModbusTcpSettingModel>>.Fail(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(
                    $"Нет доступа к файлу конфигурации: {ex.Message}");
                return ServiceResult<List<ModbusTcpSettingModel>>.Fail(ex.Message);
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(
                    $"Директория не найдена: {ex.Message}");
                return ServiceResult<List<ModbusTcpSettingModel>>.Fail(ex.Message);
            }
            catch (IOException ex)
            {
                _logger.LogError(
                    $"Ошибка ввода-вывода при работе с файлом: {ex.Message}");
                return ServiceResult<List<ModbusTcpSettingModel>>.Fail(ex.Message);
            }
            catch (InvalidDataException ex)
            {
                _logger.LogError(
                    $"Некорректные данные конфигурации: {ex.Message}");
                return ServiceResult<List<ModbusTcpSettingModel>>.Fail(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    $"Непредвиденная ошибка при загрузке конфигурации: {ex.Message}");

                _logger.LogError($"Тип ошибки: {ex.GetType().FullName}");
                _logger.LogError($"StackTrace: {ex.StackTrace}");
                return ServiceResult<List<ModbusTcpSettingModel>>.Fail(ex.Message);
            }

        }
        //получение данных конфигурации для Com порта табла
        public async Task<ServiceResult<List<SerialPortBoardSettingsModel>>> GetBoardSettingAsync()
        {
            try
            {
                //название файла
                const string fileName = "ConfigPortBoard.json";
                //Относительный путь 
                string filePath = Path.Combine(
                    AppContext.BaseDirectory,
                    "Configuration",
                    fileName
                );
                // считываем файл
                string json = await File.ReadAllTextAsync(filePath);

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };

                options.Converters.Add(new JsonStringEnumConverter());

                SerialPortsBoards config =
                    JsonSerializer.Deserialize<SerialPortsBoards>(json, options)
                    ?? new SerialPortsBoards();

                foreach (var setting in config.SerialPortBoardSetting)
                {
                    _logger.LogDebug($"Name: {setting.PortName}");
                }

                return ServiceResult<List<SerialPortBoardSettingsModel>>
                    .Ok(config.SerialPortBoardSetting);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError($"Файл не найден: {ex.Message}");
                return ServiceResult<List<SerialPortBoardSettingsModel>>.Fail(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(
                    $"Нет доступа к файлу конфигурации табла: {ex.Message}");
                return ServiceResult<List<SerialPortBoardSettingsModel>>.Fail(ex.Message);
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(
                    $"Директория файла конфигурации табла не найдена: {ex.Message}");
                return ServiceResult<List<SerialPortBoardSettingsModel>>.Fail(ex.Message);
            }
            catch (IOException ex)
            {
                _logger.LogError(
                    $"Ошибка ввода-вывода при работе с файлом табал конфигурации: {ex.Message}");
                return ServiceResult<List<SerialPortBoardSettingsModel>>.Fail(ex.Message);
            }
            catch (InvalidDataException ex)
            {
                _logger.LogError(
                    $"Некорректные данные табла конфигурации: {ex.Message}");
                return ServiceResult<List<SerialPortBoardSettingsModel>>.Fail(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    $"Непредвиденная ошибка при загрузке конфигурации: {ex.Message}");

                //Console.WriteLine($"Тип ошибки: {ex.GetType().FullName}");
                //Console.WriteLine($"StackTrace: {ex.StackTrace}");
                return ServiceResult<List<SerialPortBoardSettingsModel>>.Fail(ex.Message);
            }

        }

        // Получает настройки физических COM-портов и количество цифровых датчиков
        // на каждом порту из ConfigDigitalSensor.json.
        public async Task<ServiceResult<List<DigitalSensorPortSettingsModel>>> GetDigitalSensorSettingAsync()
        {
            // Имя и путь файла конфигурации цифровых датчиков.
            const string fileName = "ConfigDigitalSensor.json";
            string filePath = Path.Combine(
                AppContext.BaseDirectory,
                "Configuration",
                fileName);

            try
            {
                // Асинхронно читаем JSON-файл из каталога Configuration.
                string json = await File.ReadAllTextAsync(filePath);

                // В JSON параметры Parity, StopBits и Handshake записаны строками.
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                options.Converters.Add(new JsonStringEnumConverter());

                // Преобразуем JSON в список физических COM-портов.
                SerialPortsDigitalSensor config =
                    JsonSerializer.Deserialize<SerialPortsDigitalSensor>(json, options)
                    ?? new SerialPortsDigitalSensor();

                // Пустой список портов не позволяет запустить опрос датчиков.
                if (config.Settings.Count == 0)
                {
                    throw new InvalidDataException(
                        $"В файле {fileName} отсутствует список SerialPortsDigitalSensor");
                }

                _logger.LogInformation(
                    "Конфигурация цифровых датчиков загружена. Количество COM-портов: {PortCount}",
                    config.Settings.Count);

                return ServiceResult<List<DigitalSensorPortSettingsModel>>
                    .Ok(config.Settings);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError(ex, "Файл конфигурации цифровых датчиков не найден: {FilePath}", filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(ex, "Нет доступа к файлу конфигурации цифровых датчиков: {FilePath}", filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(ex, "Каталог конфигурации цифровых датчиков не найден: {FilePath}", filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
            catch (IOException ex)
            {
                _logger.LogError(ex, "Ошибка чтения конфигурации цифровых датчиков: {FilePath}", filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Некорректный JSON в конфигурации цифровых датчиков: {FilePath}", filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
            catch (InvalidDataException ex)
            {
                _logger.LogError(ex, "Некорректные данные конфигурации цифровых датчиков: {FilePath}", filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Непредвиденная ошибка загрузки конфигурации цифровых датчиков: {FilePath}",
                    filePath);
                return ServiceResult<List<DigitalSensorPortSettingsModel>>.Fail(ex.Message);
            }
        }

        // Получает настройки COM-порта, предназначенного для PN-протокола.
        // Метод возвращает список, хотя текущая конфигурация содержит один PN-порт,
        // чтобы формат был единообразным с другими конфигурациями приложения.
        public async Task<ServiceResult<List<SerialPortSettingsModel>>> GetPNSettingAsync()
        {
            try
            {
                // Имя файла конфигурации PN.
                const string fileName = "ConfigPN.json";

                // Все конфигурационные файлы хранятся в каталоге Configuration
                // рядом с исполняемым файлом приложения.
                string filePath = Path.Combine(
                    AppContext.BaseDirectory,
                    "Configuration",
                    fileName
                );

                // Асинхронно читаем содержимое JSON-файла.
                string json = await File.ReadAllTextAsync(filePath);

                // Enum-параметры COM-порта в JSON записаны строками:
                // например, "None" для Parity и "One" для StopBits.
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                options.Converters.Add(new JsonStringEnumConverter());

                // Преобразуем JSON в корневую модель SerialPortsPN.
                SerialPortsPN config =
                    JsonSerializer.Deserialize<SerialPortsPN>(json, options)
                    ?? new SerialPortsPN();

                // Записываем в журнал сведения о найденных PN-портах,
                // чтобы можно было проверить загрузку конфигурации.
                foreach (var setting in config.SerialPortPNSetting)
                {
                    _logger.LogDebug(
                        $"PN COM-порт: Id={setting.Id}, " +
                        $"Name={setting.PortName}, BaudRate={setting.BaudRate}");
                }

                // Возвращаем список настроек вызывающему коду.
                return ServiceResult<List<SerialPortSettingsModel>>
                    .Ok(config.SerialPortPNSetting);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError($"Файл конфигурации PN не найден: {ex.Message}");
                return ServiceResult<List<SerialPortSettingsModel>>.Fail(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(
                    $"Нет доступа к файлу конфигурации PN: {ex.Message}");
                return ServiceResult<List<SerialPortSettingsModel>>.Fail(ex.Message);
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(
                    $"Директория конфигурации PN не найдена: {ex.Message}");
                return ServiceResult<List<SerialPortSettingsModel>>.Fail(ex.Message);
            }
            catch (IOException ex)
            {
                _logger.LogError(
                    $"Ошибка ввода-вывода при чтении конфигурации PN: {ex.Message}");
                return ServiceResult<List<SerialPortSettingsModel>>.Fail(ex.Message);
            }
            catch (JsonException ex)
            {
                _logger.LogError(
                    $"Ошибка формата JSON в конфигурации PN: {ex.Message}");
                return ServiceResult<List<SerialPortSettingsModel>>.Fail(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    $"Непредвиденная ошибка при загрузке конфигурации PN: {ex.Message}");
                return ServiceResult<List<SerialPortSettingsModel>>.Fail(ex.Message);
            }
        }

        // Асинхронно загружает настройки калибровки PN из ConfigСalibration.json.
        // Метод возвращает список настроек, чтобы вызывающий код мог найти
        // калибровку нужного канала по свойству ChannelNumber.
        public async Task<ServiceResult<List<PNCalibrationSettingModel>>> GetPNCalibrationSettingAsync()
        {
            try
            {
                // Имя файла с настройками калибровки PN.
                const string fileName = "ConfigСalibration.json";

                // Конфигурация хранится в каталоге Configuration
                // относительно каталога запуска приложения.
                string filePath = Path.Combine(
                    AppContext.BaseDirectory,
                    "Configuration",
                    fileName
                );

                // Читаем файл асинхронно, чтобы не блокировать поток приложения.
                string json = await File.ReadAllTextAsync(filePath);

                // Имена свойств JSON сопоставляются с именами свойств модели
                // без учёта регистра символов.
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };

                // Преобразуем JSON в корневую модель с секцией PNSetting.
                PNCalibrationSettings config =
                    JsonSerializer.Deserialize<PNCalibrationSettings>(json, options)
                    ?? new PNCalibrationSettings();

                // Записываем загруженные каналы в журнал для диагностики.
                foreach (var setting in config.PNSetting)
                {
                    _logger.LogDebug(
                        $"Калибровка PN: ChannelNumber={setting.ChannelNumber}, " +
                        $"ZeroCode={setting.ZeroCode}, " +
                        $"ReferenceCode={setting.ReferenceCode}, " +
                        $"ReferenceWeight={setting.ReferenceWeight}, " +
                        $"WeightCoefficient={setting.WeightCoefficient}, " +
                        $"WeightOffset={setting.WeightOffset}");
                }

                return ServiceResult<List<PNCalibrationSettingModel>>
                    .Ok(config.PNSetting);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogError(
                    $"Файл калибровки PN не найден: {ex.Message}");
                return ServiceResult<List<PNCalibrationSettingModel>>.Fail(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(
                    $"Нет доступа к файлу калибровки PN: {ex.Message}");
                return ServiceResult<List<PNCalibrationSettingModel>>.Fail(ex.Message);
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.LogError(
                    $"Директория конфигурации калибровки PN не найдена: {ex.Message}");
                return ServiceResult<List<PNCalibrationSettingModel>>.Fail(ex.Message);
            }
            catch (IOException ex)
            {
                _logger.LogError(
                    $"Ошибка ввода-вывода при чтении калибровки PN: {ex.Message}");
                return ServiceResult<List<PNCalibrationSettingModel>>.Fail(ex.Message);
            }
            catch (JsonException ex)
            {
                _logger.LogError(
                    $"Ошибка формата JSON в файле калибровки PN: {ex.Message}");
                return ServiceResult<List<PNCalibrationSettingModel>>.Fail(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    $"Непредвиденная ошибка при загрузке калибровки PN: {ex.Message}");
                return ServiceResult<List<PNCalibrationSettingModel>>.Fail(ex.Message);
            }
        }
    }
}
