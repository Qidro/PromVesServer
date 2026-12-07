using System;
using System.Collections.Generic;
using System.Text;

namespace PromVesServer.Models
{
    public class RecognitionData
    {
        // Номер вагона
        public string Number { get; set; }
        //Название фотографии
        public string FileNamePhoto { get; set; }
        //дата и время создания фотографии
        public DateTime PhotoTime { get; set; }
    }
}
