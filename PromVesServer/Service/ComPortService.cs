using NModbus;
using NModbus.Extensions.Enron;
using NModbus.Serial;
using PromVesServer.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace PromVesServer.Service
{
    //Сервис предназначен для иницилазации com порта, получения данных с устройства (беспрерываная передача данных или по Modbus Rtu)
    //и запись полученных результатов в хранилище взвешивания
    public class ComPortService
    {
        //индификатор порта
        private readonly int IdPort;
        //индификатор устройства
        private readonly int IdSlave;
        //название порта
        private readonly string NamePort;
        private readonly SerialPort _serialPort;
        private readonly ILogger<ComPortService> _logger;
        //обьект класса, который записывает значеник com портов
        private readonly CounterStorageService _storage;
        //ялвяется ли это протоколом ModbusRtu
        private readonly bool _modbusRtu;

        // Калькулятор динамического взвешивания для цифровых датчиков.
        private readonly DynamicWeightCalculator _dynamicWeightCalculator;
        private readonly DynamicCoefficientSettings _dynamicCoefficients;

        // Количество логических датчиков на одном физическом COM-порту.
        private readonly int _sensorQuantity;
        //private readonly StringBuilder _buffer = new();
        public ComPortService(
            SerialPortSettingsModel settings,
            ILogger<ComPortService> logger,
            CounterStorageService storage,
            bool modbusRtu,
            DynamicWeightCalculator dynamicWeightCalculator,
            DynamicCoefficientSettings dynamicCoefficients)
        {
            //Индификатор порта
            IdPort = settings.Id;
            //Название порта
            NamePort = settings.PortName;
            //Id Slave
            IdSlave = settings.slaveAddress;
            //настройка порта
            _serialPort = new SerialPort
            {
                PortName = settings.PortName,
                BaudRate = settings.BaudRate,
                DataBits = settings.DataBits,
                Parity = settings.Parity,
                StopBits = settings.StopBits,
                Handshake = settings.Handshake
            };
            _logger = logger;
            _storage = storage;
            _modbusRtu = modbusRtu;
            _dynamicWeightCalculator = dynamicWeightCalculator;
            _dynamicCoefficients = dynamicCoefficients;

            // Для цифрового датчика Quantity задаётся отдельной моделью.
            // Для остальных протоколов используется один логический порт.
            _sensorQuantity = settings is DigitalSensorPortSettingsModel digitalSettings
                ? digitalSettings.Quantity
                : 1;
            //инициализация первых данных
            _storage.InitPort(IdPort);
            _logger.LogDebug(
        $"Создан ComPortService: Id={IdPort}, Port={NamePort}");
        }
        //метод открытия com порта и получение данных от устройства по выбранному протоколуы
        public async Task ConnectSerialPort(CancellationToken cancellationToken, bool stateDynamic)
        {
            var adapter = new SerialPortAdapter(_serialPort);
            var factory = new ModbusFactory();
            var master = factory.CreateRtuMaster(adapter);
            //бесконечный цикл, если будет ошибка возникает - переподключаемся к com порту
                    // Один физический порт последовательно обслуживает все
                    // логические датчики от 1 до Quantity.
                    while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    //открываем com порт
                    _serialPort.Open();
                    _logger.LogInformation("Подключили {Port}", NamePort);
                    //------------------------------------
                    //если протоколом являвется modbusRtu
                    if (_modbusRtu == true)
                    {
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            _logger.LogDebug($"Читаем: slave: "+IdSlave);
                            // Читаем Input Registers (функция 04)
                            ushort[] registers = await master.ReadInputRegistersAsync(
                        slaveAddress: (byte)IdSlave,
                        startAddress: 9,
                        numberOfPoints: 2);

                            _logger.LogDebug($"[{NamePort}] Id={IdSlave}: Registers {registers[0]}, {registers[1]}");

                            // Собираем 32-битное значение (High + Low)
                            uint raw =
                            ((uint)registers[0] << 16) |
                            registers[1];

                            int value = unchecked((int)raw);

                            _logger.LogDebug($"Raw {IdSlave} value: {value}");
                            _storage.UpdateValue(IdPort, value);
                            await Task.Delay(1000, cancellationToken);
                        }
                    }
                    else //если беспрерывная передача данных
                    {
                        //---------------------------------------------


                        while (!cancellationToken.IsCancellationRequested)
                        {
                            byte[] oneByte = new byte[1];
                            byte[] packet = new byte[11];
                            // ---------- Ищем начало пакета ----------
                            //byte[] oneByte = new byte[1];

                            do
                            {
                                int read = await _serialPort.BaseStream.ReadAsync(
                                    oneByte.AsMemory(0, 1),
                                    cancellationToken);

                                if (read == 0)
                                    continue;

                            } while (oneByte[0] != 0x02);

                            // ---------- Нашли STX ----------
                            //byte[] packet = new byte[11];
                            packet[0] = 0x02;

                            int received = 1;

                            while (received < packet.Length)
                            {
                                int read = await _serialPort.BaseStream.ReadAsync(
                                    packet.AsMemory(received, packet.Length - received),
                                    cancellationToken);

                                if (read == 0)
                                    continue;

                                received += read;
                            }

                            // ---------- Проверяем ETX ----------
                            if (packet[10] != 0x03)
                            {
                                _logger.LogWarning(
                                    "Некорректный пакет: {Packet}",
                                    BitConverter.ToString(packet));

                                continue;
                            }

                            // ---------- Получаем вес ----------
                            string weight = Encoding.ASCII.GetString(packet, 3, 7);

                            if (!int.TryParse(weight, out int value))
                            {
                                _logger.LogWarning(
                                    "Ошибка преобразования веса: {Weight}",
                                    weight);

                                continue;
                            }

                            //_logger.LogDebug(
                            //    "Получил сообщение {Port}: {Value}",
                            //    NamePort,
                            //    value);

                            _storage.UpdateValue(IdPort, value);
                            if (stateDynamic)
                            {
                                // Обработка динамического обновления состояния
                                _dynamicWeightCalculator.AddMeasurement(
                                    IdPort,
                                    value,
                                    _dynamicCoefficients.GetCoefficient(IdPort));
                            }
                        }
                    }
                    
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation($"Порт {NamePort} остановлен");
                }
                catch (UnauthorizedAccessException)
                {
                    //Console.WriteLine("{NamePort} уже используется:", NamePort);
                    _logger.LogInformation($"{NamePort} используется");
                }
                catch (IOException)
                {
                  //  Console.WriteLine("Порт не найден: "+ NamePort);
                    _logger.LogInformation($"Порт {NamePort} не найден");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ошибка COM-порта: " + NamePort);
                }
                finally
                {
                    try
                    {
                        // После ошибки закрываем порт перед повторным подключением.
                        if (_serialPort.IsOpen)
                            _serialPort.Close();

                        // Ждём перед повторной попыткой подключения.
                        // Ожидание пропускается, если сервис уже остановлен.
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            await Task.Delay(3000, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Отмена задержки является штатным завершением работы,
                        // а не ошибкой COM-порта.
                        _logger.LogDebug("Ожидание повторного подключения отменено для порта {Port}", NamePort);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.LogError(ex, "Нет доступа при закрытии порта {Port}", NamePort);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogError(ex, "Ошибка ввода-вывода при закрытии порта {Port}", NamePort);
                    }
                    catch (InvalidOperationException ex)
                    {
                        _logger.LogError(ex, "Некорректное состояние порта {Port} при завершении цикла", NamePort);
                    }
                    catch (Exception ex)
                    {
                        // Защищаем метод от выхода исключения из finally,
                        // чтобы ошибка очистки не остановила весь сервис.
                        _logger.LogError(ex, "Ошибка завершения работы с портом {Port}", NamePort);
                    }
                }
            }
        }

        public async Task ConnectSerialPortTitan(CancellationToken cancellationToken)
        {
            //бесконечный цикл, если будет ошибка возникает - переподключаемся к com порту
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    _serialPort.Open();

                    _logger.LogInformation("Подключили {Port}", NamePort);

                    byte[] buffer = new byte[1024];
                    StringBuilder messageBuffer = new();

                    while (!cancellationToken.IsCancellationRequested)
                    {
                        int count = await _serialPort.BaseStream.ReadAsync(
                            buffer.AsMemory(0, buffer.Length),
                            cancellationToken);

                        if (count <= 0)
                            continue;

                        string data = Encoding.ASCII.GetString(buffer, 0, count);

                        //_logger.LogInformation(
                        //    "RAW {Port}: [{Data}]",
                        //    NamePort,
                        //    data);

                        messageBuffer.Append(data);

                        // Весы заканчивают сообщение \r\n
                        while (true)
                        {
                            string current = messageBuffer.ToString();

                            int endIndex = current.IndexOf("\r\n", StringComparison.Ordinal);

                            if (endIndex < 0)
                                break;

                            string message = current[..endIndex];

                            // Удаляем обработанное сообщение
                            messageBuffer.Remove(0, endIndex + 2);

                            // Например: "n00838.8kg"
                            if (TryParseWeight(message, out decimal weight))
                            {
                                //_logger.LogInformation(
                                //    "Вес {Port}: {Weight} кг",
                                //    NamePort,
                                //    weight);
                                _logger.LogDebug(weight.ToString());
                                _storage.UpdateValue(IdPort, weight);
                            }
                            else
                            {
                                _logger.LogDebug("не удалось перевести в int");
                                //_logger.LogWarning(
                                //    "Не удалось распарсить вес: [{Message}]",
                                //    message);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("{NamePort} остановлен", NamePort);
                }
                catch (UnauthorizedAccessException)
                {
                    _logger.LogDebug("{NamePort} уже используется:", NamePort);
                    _logger.LogInformation("порт используется");
                }
                catch (IOException)
                {
                    _logger.LogDebug("Порт не найден: " + NamePort);
                    _logger.LogInformation("порт не найден");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ошибка COM-порта: " + NamePort);
                }
                finally
                {
                    try
                    {
                        // После ошибки закрываем порт перед повторным подключением.
                        if (_serialPort.IsOpen)
                            _serialPort.Close();

                        // Ждём перед повторной попыткой подключения.
                        // Ожидание пропускается, если сервис уже остановлен.
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            await Task.Delay(3000, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Отмена задержки является штатным завершением работы,
                        // а не ошибкой COM-порта.
                        _logger.LogDebug("Ожидание повторного подключения отменено для порта {Port}", NamePort);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.LogError(ex, "Нет доступа при закрытии порта {Port}", NamePort);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogError(ex, "Ошибка ввода-вывода при закрытии порта {Port}", NamePort);
                    }
                    catch (InvalidOperationException ex)
                    {
                        _logger.LogError(ex, "Некорректное состояние порта {Port} при завершении цикла", NamePort);
                    }
                    catch (Exception ex)
                    {
                        // Защищаем метод от выхода исключения из finally,
                        // чтобы ошибка очистки не остановила весь сервис.
                        _logger.LogError(ex, "Ошибка завершения работы с портом {Port}", NamePort);
                    }
                }
            }
        }

        // Открывает COM-порт и постоянно запрашивает значения всех цифровых
        // датчиков, подключённых к нему. Адреса датчиков идут от 1 до Quantity.
        public async Task ReadDigitalSensorAsync(CancellationToken cancellationToken, bool stateDynamic)
        {
            //При ошибке COM-порта внешний цикл закрывает порт, ждёт и пытается
            //подключится повторно
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // Символ CR используется как разделитель ответа датчика.
                    _serialPort.NewLine = "\r";
                    _serialPort.ReadTimeout = 5000;
                    _serialPort.Open();
                    _logger.LogInformation("Подключили цифровой датчик {Port}", NamePort);

                    while (!cancellationToken.IsCancellationRequested)
                    {
                        for (int sensorId = 1;
                             sensorId <= _sensorQuantity && !cancellationToken.IsCancellationRequested;
                             sensorId += 2)
                        {
                            int secondSensorId = sensorId + 1;

                            // Для одной записи опрашиваем два физических датчика:
                            // 1-2, 3-4, 5-6 и 7-8. Результат пары сохраняется
                            // под идентификатором первого датчика.
                            var firstRead = await TryReadDigitalSensorValueAsync(
                                sensorId,
                                cancellationToken);
                            var secondRead = secondSensorId <= _sensorQuantity
                                ? await TryReadDigitalSensorValueAsync(
                                    secondSensorId,
                                    cancellationToken)
                                : (Success: false, Weight: 0m);

                            if (firstRead.Success && secondRead.Success)
                            {
                                decimal pairWeight = firstRead.Weight + secondRead.Weight;
                                _storage.UpdateValue(sensorId, pairWeight);

                                if (stateDynamic)
                                {
                                    _dynamicWeightCalculator.AddMeasurement(
                                        sensorId,
                                        pairWeight,
                                        _dynamicCoefficients.GetCoefficient((sensorId + 1) / 2));
                                }
                            }
                            else
                            {
                                _logger.LogWarning(
                                    "Не удалось получить оба значения пары цифровых датчиков {FirstSensorId}-{SecondSensorId}",
                                    sensorId,
                                    secondSensorId);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Отмена является штатным завершением работы приложения.
                    _logger.LogInformation("Цифровой датчик {Port} остановлен", NamePort);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogDebug(ex, "COM-порт {Port} уже используется", NamePort);
                    _logger.LogInformation("Порт {Port} используется", NamePort);
                }
                catch (IOException ex)
                {
                    _logger.LogDebug(ex, "Порт {Port} не найден или недоступен", NamePort);
                    _logger.LogInformation("Порт {Port} не отвечает", NamePort);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ошибка COM-порта цифрового датчика: {Port}", NamePort);
                }
                finally
                {
                    try
                    {
                        // Закрываем порт перед следующей попыткой подключения.
                        if (_serialPort.IsOpen)
                            _serialPort.Close();

                        if (!cancellationToken.IsCancellationRequested)
                            await Task.Delay(3000, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        _logger.LogDebug(
                            "Ожидание повторного подключения отменено для порта {Port}", NamePort);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "Ошибка завершения работы с портом цифрового датчика {Port}", NamePort);
                    }
                }
            }
        }

        // Запрашивает и преобразует значение одного цифрового датчика.
        private async Task<(bool Success, decimal Weight)> TryReadDigitalSensorValueAsync(
            int sensorId,
            CancellationToken cancellationToken)
        {
            string command = $"VAL{sensorId:D2}\r";
            byte[] commandBytes = Encoding.ASCII.GetBytes(command);

            await _serialPort.BaseStream.WriteAsync(commandBytes, cancellationToken);
            await _serialPort.BaseStream.FlushAsync(cancellationToken);

            _logger.LogDebug(
                "[{Port}] Отправлена команда датчику {SensorId}: {Command}",
                NamePort,
                sensorId,
                command.Replace("\r", "\\r"));

            string message = await ReadDigitalSensorResponseAsync(cancellationToken);
            _logger.LogDebug(
                "[{Port}] Ответ датчика {SensorId}: {Response}",
                NamePort,
                sensorId,
                message);

            if (TryParseDigitalSensorWeight(message, out decimal weight))
            {
                return (true, weight);
            }

            _logger.LogWarning(
                "Не удалось преобразовать ответ цифрового датчика {SensorId} в вес: {Response}",
                sensorId,
                message);
            return (false, 0m);
        }

        // Читает ответ цифрового датчика до символа CR.
        // Метод учитывает, что один ответ может быть разделён на несколько чтений.
        private async Task<string> ReadDigitalSensorResponseAsync(CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[256];
            var response = new StringBuilder();

            while (!cancellationToken.IsCancellationRequested)
            {
                int count = await _serialPort.BaseStream.ReadAsync(
                    buffer.AsMemory(0, buffer.Length), cancellationToken);

                if (count == 0)
                    continue;

                // Добавляем очередную часть ответа и проверяем наличие конца сообщения.
                response.Append(Encoding.ASCII.GetString(buffer, 0, count));
                int endIndex = response.ToString().IndexOf('\r');
                if (endIndex >= 0)
                    return response.ToString()[..endIndex].Trim();
            }

            return string.Empty;
        }

        private static bool TryParseWeight(
        string message,
         out decimal weight)
        {
            weight = 0;

            message = message.Trim();

            // Убираем управляющий символ/префикс w
            message = message.TrimStart('w');

            // Теперь ожидаем:
            // n00838.8kg

            if (!message.StartsWith('n'))
                return false;

            message = message[1..];

            if (!message.EndsWith("kg", StringComparison.OrdinalIgnoreCase))
                return false;

            message = message[..^2];

            return decimal.TryParse(
                message,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out weight);
        }

        // Преобразует ответ цифрового датчика в вес.
        // Пример ответа: \x02  0000000\x03, где \x02 — STX, а \x03 — ETX.
        // Управляющие символы и пробелы удаляются, после чего из сообщения
        // извлекается первое целое или дробное числовое значение.
        private static bool TryParseDigitalSensorWeight(string message, out decimal weight)
        {
            weight = 0;

            if (string.IsNullOrWhiteSpace(message))
                return false;

            string cleanMessage = message
                .Replace("\u0002", string.Empty)
                .Replace("\u0003", string.Empty)
                .Trim();

            Match match = Regex.Match(cleanMessage, @"[-+]?\d+(?:[.,]\d+)?");
            if (!match.Success)
                return false;

            string number = match.Value.Replace(',', '.');
            return decimal.TryParse(
                number,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out weight);
        }
    }
}
