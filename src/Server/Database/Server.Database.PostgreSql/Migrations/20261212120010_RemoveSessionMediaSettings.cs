using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.PostgreSql.Migrations
{
    /// <summary>
    /// How media travel is chosen by those who send and receive them, so the sessions keep no settings of it. Written
    /// by hand, with no target model: the model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261212120010_RemoveSessionMediaSettings")]
    public partial class RemoveSessionMediaSettings : Migration
    {
        private static readonly string[] Columns =
        [
            "AudioCodec", "CameraCodec", "IsAudioNackEnabled", "IsOpusFecEnabled", "IsVideoNackEnabled",
            "IsVideoRtxEnabled", "IsVoiceDtxEnabled", "KeyFrameRequestDelayMs", "OpusPacketLossPercent", "ScreenCodec",
            "VideoJitterBufferMs", "VoiceJitterBufferMs"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var column in Columns)
                migrationBuilder.DropColumn(name: column, table: "HybridSessions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The defaults of before: VP8 = 3, H264 = 1, Opus = 1
            migrationBuilder.AddColumn<int>(name: "AudioCodec", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 1);
            migrationBuilder.AddColumn<int>(name: "CameraCodec", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 3);
            migrationBuilder.AddColumn<bool>(name: "IsAudioNackEnabled", table: "HybridSessions",
                type: "boolean", nullable: false, defaultValue: false);
            migrationBuilder.AddColumn<bool>(name: "IsOpusFecEnabled", table: "HybridSessions",
                type: "boolean", nullable: false, defaultValue: true);
            migrationBuilder.AddColumn<bool>(name: "IsVideoNackEnabled", table: "HybridSessions",
                type: "boolean", nullable: false, defaultValue: true);
            migrationBuilder.AddColumn<bool>(name: "IsVideoRtxEnabled", table: "HybridSessions",
                type: "boolean", nullable: false, defaultValue: true);
            migrationBuilder.AddColumn<bool>(name: "IsVoiceDtxEnabled", table: "HybridSessions",
                type: "boolean", nullable: false, defaultValue: true);
            migrationBuilder.AddColumn<int>(name: "KeyFrameRequestDelayMs", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 1000);
            migrationBuilder.AddColumn<int>(name: "OpusPacketLossPercent", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 10);
            migrationBuilder.AddColumn<int>(name: "ScreenCodec", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 1);
            migrationBuilder.AddColumn<int>(name: "VideoJitterBufferMs", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 200);
            migrationBuilder.AddColumn<int>(name: "VoiceJitterBufferMs", table: "HybridSessions",
                type: "integer", nullable: false, defaultValue: 100);
        }
    }
}
