using System.ComponentModel.DataAnnotations.Schema;

namespace HemFoundation.DTOs
{
    

    [Table("view_wj_syllabus")] // Update to your actual PostgreSQL view name
    public class SyllabusViewItem
    {
        [Column("syllabusid")]
        public int SyllabusId { get; set; }

        [Column("competitionyear")]
        public string? CompetitionYear { get; set; }

        [Column("standard_")]
        public string? Standard { get; set; }

        [Column("maincourseid")]
        public int? MainCourseId { get; set; }

        [Column("courseid")]
        public int? CourseId { get; set; }

        [Column("quizid")]
        public int? QuizId { get; set; }

        [Column("instituteid")]
        public int? InstituteId { get; set; }

        [Column("maincoursename")]
        public string? MainCourseName { get; set; }

        [Column("maincoursedescription")]
        public string? MainCourseDescription { get; set; }

        [Column("coursename")]
        public string? CourseName { get; set; }

        [Column("maincourseorderno")]
        public int? MainCourseOrderNo { get; set; }

        [Column("quizname")]
        public string? QuizName { get; set; }

        [Column("categoryname")]
        public string? CategoryName { get; set; }

        [Column("subcategoryname")]
        public string? SubCategoryName { get; set; }

        [Column("orderno")]
        public int? OrderNo { get; set; }
    }
}
