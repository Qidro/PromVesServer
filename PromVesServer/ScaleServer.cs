using PromVesServer.Models;
using PromVesServer.Service;
using System.Reflection.PortableExecutable;

namespace PromVesServer
{
    public class ScaleServer : BackgroundService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<ScaleServer> _logger;
        private readonly ILoggerFactory _loggerFactory;
        //общий обьект для других классов, отвечает за сохранение данных с com портов
        private readonly CounterStorageService _storage;
        //
        private readonly DynamicWeightCalculator _dynamicWeightCalculator;
        // Singleton-агрегатор хранит завершённые вагоны и суммирует результаты
        // боковых сторон, поступающие от DynamicWeightCalculator.
        private readonly RailcarWeightAggregator _railcarWeightAggregator;
        private readonly RailcarWeightStorageService _railcarWeightStorage;
        private readonly CounterStoragePNService _storagePN;
        private readonly ConfiguratorService _configuratorService;
        private readonly CameraCaptureService _cameraCaptureService;
        private readonly CameraStatusVideo _cameraStatusVideo;
        private readonly CameraStatusPhoto _cameraStatusPhoto;
        private readonly IHostApplicationLifetime _hostApplicationLifetime;
        //конфигурацич modbus
        //private readonly ModbusTcpService _modbusTcpService;
        public ScaleServer(IConfiguration configuration, ILogger<ScaleServer> logger, ILoggerFactory loggerFactory, 
            CounterStorageService storage, CounterStoragePNService storagePN, ConfiguratorService configuratorService,
            CameraCaptureService cameraCaptureService, CameraStatusVideo cameraStatusVideo,
             CameraStatusPhoto cameraStatusPhoto, DynamicWeightCalculator dynamicWeightCalculator,
             RailcarWeightAggregator railcarWeightAggregator,
             RailcarWeightStorageService railcarWeightStorage,
             IHostApplicationLifetime hostApplicationLifetime)
        {
            _configuration = configuration;
            _logger = logger;
            _loggerFactory = loggerFactory;
            _storage = storage;
            _storagePN = storagePN;
            _configuratorService = configuratorService;
            _cameraCaptureService = cameraCaptureService;
            _cameraStatusVideo = cameraStatusVideo;
            _cameraStatusPhoto = cameraStatusPhoto;
            _hostApplicationLifetime = hostApplicationLifetime;
            _dynamicWeightCalculator = dynamicWeightCalculator;
            _railcarWeightAggregator = railcarWeightAggregator;
            _railcarWeightStorage = railcarWeightStorage;
            // После завершения взвешивания одной стороны результат передаётся
            // агрегатору. Он дождётся остальных активных COM-портов и только
            // после этого добавит общий вес вагона в свой список.
            _dynamicWeightCalculator.WeighingCompleted += _railcarWeightAggregator.AddMeasurement;
        }
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            //сохраняем конфигурацию каждого com порта
            var ports = _configuration
            .GetSection("SerialPorts")
            .Get<List<SerialPortSettingsModel>>();
            //лист, где будут храниться ссылки на фоновые операции
            var tasks = new List<Task>();
            //получаем конфигурацию протоколов
            var resutConfig = _configuratorService.GetConfigProtocol();
            //получаем конфигурацию табла
            var resutConfigBoard = await _configuratorService.GetBoardSettingAsync();
            //проверяем на успешность
            if (resutConfig.Success == false || resutConfig.Data == null)
            {
                _logger.LogError($"Произошла ошибка получения master-конфигурации, причина: {resutConfig.Message}");
                _hostApplicationLifetime.StopApplication();
                return;
                //resutConfig.Data.Protocol = "St";
                //resutConfig.Data.Board = "YHLBoard";
            }
            //получение коэффициента динамического взвешивания из файла конфигурации 
            //сохранение его в DynamicWeightCalculator
            var dynamicCoefficients = _configuratorService.LoadDynamicCoefficients();
            _dynamicWeightCalculator.SetDeviationCoefficient(
                dynamicCoefficients.DeviationCoefficient);
            if (resutConfig.Data.Board == "YHLBoard")
            {
                if (resutConfigBoard.Success == true)
                {
                    foreach (var ConfigBoard in resutConfigBoard.Data)
                    {
                        _logger.LogDebug("Записываем com порт табла");
                        //создаем для каждого обьекта свой logger
                        var readerLogger = _loggerFactory.CreateLogger<BoardService>();

                        var _boardService = new BoardService(ConfigBoard,
                            readerLogger,
                            _storage);

                        //создание нового компонента в List
                        tasks.Add(
                            _boardService.PrintBoardAsync(stoppingToken));
                    }
                }
                else
                {
                    _logger.LogError($"Произошла ошибка получения конфигурации для табла, причина: {resutConfigBoard.Message}");
                }
            }
            else if (resutConfig.Data.Board == "GreenBoard")
            {
                //проверка на успешность получения конфигурации табла
                if (resutConfigBoard.Success == true)
                {
                    foreach (var ConfigBoard in resutConfigBoard.Data)
                    {
                        _logger.LogDebug("Записываем com порт табла");
                        //создаем для каждого обьекта свой logger
                        var readerLogger = _loggerFactory.CreateLogger<BoardService>();

                        var _boardService = new BoardService(ConfigBoard,
                            readerLogger,
                            _storage);

                        //создание нового компонента в List
                        tasks.Add(
                            _boardService.PrintGreenBoardAsync(stoppingToken));
                    }
                }
                else
                {
                    _logger.LogError($"Произошла ошибка получения конфигурации для табла, причина: {resutConfigBoard.Message}");
                }
            }
            //проверяем заданные параметры
            if (resutConfig.Data.Protocol == "St" || resutConfig.Data.Protocol == "ModbusRtu")
            {
                // Набор поддерживаемых сторон определяется выбранным протоколом
                // и фактическими портами из ConfigPort.json.
                _railcarWeightAggregator.InitializeSupportedPortIds(
                    resutConfig.Data.Protocol,
                    ports.Select(port => port.Id));

                // Передаём агрегатору только реально настроенные COM-порты.
                // Остальные боковые стороны вагона будут иметь вес 0.
                _railcarWeightAggregator.SetActivePorts(ports.Select(port => port.Id));

                //перебираем ports с конфигурациями com портов 
                foreach (var port in ports)
                {
                    _logger.LogDebug("Записываем com порт");
                    //создаем для каждого обьекта свой logger
                    var readerLogger = _loggerFactory.CreateLogger<ComPortService>();

                    var _comPortService = new ComPortService(port,
                        readerLogger,
                        _storage,
                        resutConfig.Data.Protocol == "ModbusRtu",
                        _dynamicWeightCalculator,
                        dynamicCoefficients);
                        
                    //создание нового компонента в List
                    tasks.Add(
                        _comPortService.ConnectSerialPort(stoppingToken, resutConfig.Data.StateDynamic));
                }
            }
            else if(resutConfig.Data.Protocol == "Titan")
            {
                foreach (var port in ports)
                {
                    _logger.LogDebug("Записываем com порт для Titan");
                    //создаем для каждого обьекта свой logger
                    var readerLogger = _loggerFactory.CreateLogger<ComPortService>();

                    var _comPortService = new ComPortService(port,
                        readerLogger,
                        _storage,
                        resutConfig.Data.Protocol == "Titan",
                        _dynamicWeightCalculator,
                        dynamicCoefficients);
                    //создание нового компонента в List
                    tasks.Add(
                        _comPortService.ConnectSerialPortTitan(stoppingToken));
                }
                //ConnectSerialPortTitan
            }
            else if(resutConfig.Data.Protocol == "ModbusTcp")
            {
                //вызов метода получения конфигурации
                var result = await _configuratorService.GetModbusTcpSettingAsync();
                //проверка результата
                if (result.Success == true)
                {
                    //перебираем ports с конфигурациями com портов 
                    foreach (var settingConnect in result.Data)
                    {
                        _logger.LogDebug("Записываем данные подключения");
                        //создаем для каждого обьекта свой logger
                        var readerLogger = _loggerFactory.CreateLogger<ModbusTcpService>();

                        var _comPortService = new ModbusTcpService(
                            readerLogger,
                            _storage,
                            settingConnect);

                        //создание нового компонента в List
                        tasks.Add(
                            _comPortService.ConnectMosbucTcp(stoppingToken));
                    }
                }
                else
                {
                    _logger.LogError("Произошла ошибка получения конфигурации настроек ModbusTcp, причина:" + result.Message);
                    _hostApplicationLifetime.StopApplication();
                    return;
                }
            }
            else if (resutConfig.Data.Protocol == "PN")
            {
                var result = await _configuratorService.GetPNSettingAsync();
                //вызов метода получения конфигурации
                var resultСoefficientPN = await _configuratorService.GetPNCalibrationSettingAsync();
                // Останавливаем запуск PN, если загрузка завершилась ошибкой
                // или данные калибровки отсутствуют.
                if (!resultСoefficientPN.Success || resultСoefficientPN.Data == null)
                {
                    _logger.LogError("Произошла ошибка получения калибровочных данных для прибора PN, причина:" + resultСoefficientPN.Message);
                    _hostApplicationLifetime.StopApplication();
                    return;
                }
                //проверка результата
                if (result.Success == true && result.Data != null)
                {
                    //перебираем ports с конфигурациями com портов 
                    foreach (var settingConnectPN in result.Data)
                    {
                        _logger.LogDebug("Записываем данные подключения PN");
                        //создаем для каждого обьекта свой logger
                        var readerLogger = _loggerFactory.CreateLogger<PNService>();
                        //вызов конструктора
                        var _comPortService = new PNService(
                            settingConnectPN,
                            readerLogger,
                            _storagePN,
                            _storage,
                            resultСoefficientPN.Data
                            );
                        tasks.Add(Task.Run(
                            () => tasks.Add(_comPortService.ConnectPortPN(stoppingToken))));
                        //создание нового компонента в List

                    }
                }
                else
                {
                    _logger.LogError("Произошла ошибка получения конфигурации com порта прибора PN, причина:" + result.Message);
                    _hostApplicationLifetime.StopApplication();
                    return;
                }
            }
            else if (resutConfig.Data.Protocol == "DigitalSensor") //для цифровых датчиков
            {
                var digitalSettingsResult =
                    await _configuratorService.GetDigitalSensorSettingAsync();

                if (!digitalSettingsResult.Success || digitalSettingsResult.Data == null)
                {
                    _logger.LogError(
                        "Произошла ошибка получения конфигурации цифровых датчиков, причина: {Message}",
                        digitalSettingsResult.Message);
                    _hostApplicationLifetime.StopApplication();
                    return;
                }

                var digitalSettings = digitalSettingsResult.Data;
                int quantity = digitalSettings[0].Quantity/2;
                if (quantity < 1 ||
                    digitalSettings.Any(setting => setting.Quantity/2 != quantity))
                {
                    _logger.LogError(
                        "Некорректное количество цифровых датчиков. Для всех портов Quantity должен быть одинаковым и больше нуля");
                    _hostApplicationLifetime.StopApplication();
                    return;
                }

                // Quantity задаёт логические датчики, а не физические COM-порты.
                _railcarWeightAggregator.InitializeSupportedPortIds(
                    resutConfig.Data.Protocol,
                    Enumerable.Empty<int>(),
                    quantity);
                _railcarWeightAggregator.SetActiveSensorCount(quantity);

                foreach (var setting in digitalSettings)
                {
                    _logger.LogDebug("Записываем COM-порт цифровых датчиков {Port}", setting.PortName);
                    var readerLogger = _loggerFactory.CreateLogger<ComPortService>();

                    var _comPortService = new ComPortService(setting,
                        readerLogger,
                        _storage,
                        false,
                        _dynamicWeightCalculator,
                        dynamicCoefficients);

                    tasks.Add(
                        _comPortService.ReadDigitalSensorAsync(stoppingToken, resutConfig.Data.StateDynamic));
                }
            }
            else
            {
                _logger.LogError("Произошла ошибка получения конфигурации протокола, причина: неизвестный протокол");
                _hostApplicationLifetime.StopApplication();
                return;
            }
            // Загружаем и проверяем конфигурацию камер.
            // Задачи подключения создаются только после успешного результата.
            var camerasConfigResult = await _cameraCaptureService.GetConfigurationAsync(stoppingToken);
            if (!resutConfig.Data.UseCameraPhoto &&
                !resutConfig.Data.UseCameraVideo &&
                !resutConfig.Data.Recognition)
            {
                _logger.LogInformation("Камеры не будут запущены, так как фото, видео и распознавание отключены.");
            }
            else if (!camerasConfigResult.Success || camerasConfigResult.Data == null)
            {
                _logger.LogError("Произошла ошибка получения конфигурации камер, причина: {Message}", camerasConfigResult.Message);
            }
            else if (camerasConfigResult.Data.Cameras == null || camerasConfigResult.Data.Cameras.Count == 0)
            {
                _logger.LogWarning("Конфигурация камер пуста. Камеры не будут запущены.");
            }
            else
            {
                _logger.LogInformation("Конфигурация камер успешно загружена");
                // Для каждой камеры добавляем отдельную фоновую задачу в общий список.
                // Task.WhenAll в конце ExecuteAsync будет ждать и задачи камер тоже.
                foreach (var camera in camerasConfigResult.Data.Cameras)
                {
                    _logger.LogInformation($"Запуск камеры {camera.Id}, типа: {camera.Type}");
                    if (camera.Type == "video" && resutConfig.Data.UseCameraVideo)
                    {
                        tasks.Add(Task.Run(
                            () => _cameraCaptureService.RecordVideoAsync(
                                camera,
                                camera.Id,
                                stoppingToken,
                                _cameraStatusVideo),
                            stoppingToken));
                    }
                    else if (camera.Type == "photo" && resutConfig.Data.UseCameraPhoto)
                    {
                        // Задача ждёт команду CapturePhoto от клиента, делает
                        // одну фотографию в папку PhotoWagon и возвращает
                        // её имя через общий статус CameraStatusPhoto.
                        tasks.Add(Task.Run(
                            () => _cameraCaptureService.CapturePhotoAsync(
                                camera,
                                camera.Id,
                                stoppingToken,
                                _cameraStatusPhoto),
                            stoppingToken));
                    }
                    else if (camera.Type == "recognition" && resutConfig.Data.Recognition)
                    {
                        tasks.Add(Task.Run(
                         () => _cameraCaptureService.CaptureCameraAsync(
                         camera,
                         camera.Id,
                         stoppingToken,
                         _cameraStatusPhoto),
                         stoppingToken));
                        // Очистка запускается отдельно от захвата. Даже если камера
                        // временно недоступна, её каталог продолжит очищаться.
                        // Обе задачи получают один stoppingToken и завершаются вместе
                        // при штатной остановке приложения.
                        tasks.Add(Task.Run(
                            () => _cameraCaptureService.CleanupOldPhotosAsync(
                                camera.Id,
                                stoppingToken,
                                _cameraStatusPhoto),
                            stoppingToken));
                    }
                }

            }
            


            //отдельный логер для класса TcpServerService
            var readerLoggerTcpServerService = _loggerFactory.CreateLogger<TcpServerService>();
            // Передаём тот же singleton CameraStatusVideo, который используется камерой.
            TcpServerService tcp = new TcpServerService(
                readerLoggerTcpServerService,
                _storage,
                _storagePN,
                _cameraStatusVideo,
                _cameraStatusPhoto,
                _railcarWeightStorage,
                resutConfig.Data.Protocol);
            //добавляем работу TCP/IP сервера в колекцию задач
            tasks.Add(tcp.StartAsync(stoppingToken));
            //сервер для ПН на порту 5003
            if (resutConfig.Data.Protocol == "PN")
            {
                tasks.Add(tcp.StartPNAsync(stoppingToken));
            }
            //сервер результатов динамического взвешивания на порту 5004
            if (resutConfig.Data.StateDynamic == true)
            {
                tasks.Add(tcp.StartDynamicWeightAsync(stoppingToken));
            }
            // Сервер команд на порту 5005 используется для видеозаписи,
            // фотографий и управления приложением распознавания вагонов.
            if (resutConfig.Data.UseCameraPhoto ||
                resutConfig.Data.UseCameraVideo ||
                resutConfig.Data.Recognition)
            {
                tasks.Add(tcp.StartVideoAsync(stoppingToken));
            }
            // Сервер распознавания запускается только при включённом параметре
            // Recognition в GeneralConfigurator.json.
            if (resutConfig.Data.Recognition == true)
            {
                tasks.Add(tcp.StartRecognitionAsync(stoppingToken));
                tasks.Add(tcp.StartRecognitionResultAsync(stoppingToken));
            }

            //отдельный логер для класса FileService
            var readerLoggerFileService = _loggerFactory.CreateLogger<FileService>();
            FileService _fileService = new FileService(readerLoggerFileService, _storage);
            //добавляем работу изменения файла 1С сервера в колекцию задач
            tasks.Add(_fileService.LoadAsync(stoppingToken));

            //запускаем все задачи
            await Task.WhenAll(tasks);
            //while (!stoppingToken.IsCancellationRequested)
            //{
            //    if (logger.IsEnabled(LogLevel.Information))
            //    {
            //        logger.LogInformation("Worker running at: {time}", DateTimeOffset.Now);
            //    }
            //    await Task.Delay(1000, stoppingToken);
            //}
        }

    }
}
